using Microsoft.EntityFrameworkCore;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Application.Auditing;
using OpenPortal.Access.Application.Contracts;
using OpenPortal.Access.Domain;
using OpenPortal.Access.Domain.Applications;
using OpenPortal.Access.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Auditing;
using OpenPortal.SharedKernel.Results;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Access.Infrastructure.Services;

/// <summary>Administration of the applications that sign in through the portal.</summary>
internal sealed class ApplicationRegistryService : IApplicationRegistryService
{
    private readonly AccessDbContext _db;
    private readonly OidcClientRegistry _clients;
    private readonly IAccessAdminAuthorization _authorization;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly WebhookSecretProtector _webhookSecrets;
    private readonly AccessLogoutOutbox _logoutOutbox;

    public ApplicationRegistryService(
        AccessDbContext db,
        OidcClientRegistry clients,
        IAccessAdminAuthorization authorization,
        IClock clock,
        IAuditTrail audit,
        WebhookSecretProtector webhookSecrets,
        AccessLogoutOutbox logoutOutbox)
    {
        _webhookSecrets = webhookSecrets;
        _logoutOutbox = logoutOutbox;
        _db = db;
        _clients = clients;
        _authorization = authorization;
        _clock = clock;
        _audit = audit;
    }

    public async Task<Result<IReadOnlyList<ApplicationDto>>> ListAsync(CancellationToken cancellationToken)
    {
        var guard = await _authorization.EnsureCanAsync(AccessOperation.ListApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<IReadOnlyList<ApplicationDto>>.Failure(guard.Error);
        }

        var applications = await _db.Applications.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);

        var userCounts = await _db.UserGrants
            .GroupBy(grant => grant.ApplicationId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Key, row => row.Count, cancellationToken)
            .ConfigureAwait(false);

        var groupCounts = await _db.GroupGrants
            .GroupBy(grant => grant.ApplicationId)
            .Select(group => new { group.Key, Count = group.Count() })
            .ToDictionaryAsync(row => row.Key, row => row.Count, cancellationToken)
            .ConfigureAwait(false);

        // Waiting applications first: they are the ones that need an administrator.
        IReadOnlyList<ApplicationDto> result = applications
            .OrderBy(application => application.Status == ApplicationStatus.Pending ? 0 : 1)
            .ThenBy(application => application.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(application => application.ToDto(
                userCounts.GetValueOrDefault(application.Id),
                groupCounts.GetValueOrDefault(application.Id)))
            .ToList();

        return Result<IReadOnlyList<ApplicationDto>>.Success(result);
    }

    public async Task<Result<ApplicationDto>> GetAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<ApplicationDto>.Failure(guard.Error);
        }

        var application = await FindAsync(applicationId, cancellationToken).ConfigureAwait(false);

        return application is null
            ? Result<ApplicationDto>.Failure(AccessErrors.ApplicationNotFound)
            : Result<ApplicationDto>.Success(await ToDtoAsync(application, cancellationToken).ConfigureAwait(false));
    }

    public async Task<Result<ApplicationSecretDto>> CreateAsync(
        CreateApplicationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(guard.Error);
        }

        var clientType = request.ClientType?.Trim().ToLowerInvariant() switch
        {
            null or "" or ApplicationClientTypes.Confidential => ApplicationClientType.Confidential,
            ApplicationClientTypes.Public => ApplicationClientType.Public,
            _ => (ApplicationClientType)(-1),
        };

        var now = _clock.UtcNow;
        var created = PortalApplication.CreateManual(
            Guid.NewGuid(),
            request.ClientId,
            new ApplicationDetails(
                request.DisplayName,
                request.Description,
                request.BaseUrl,
                request.RedirectUris ?? [],
                request.PostLogoutRedirectUris ?? [],
                string.IsNullOrWhiteSpace(request.BackChannelLogoutUri) ? null : request.BackChannelLogoutUri),
            now,
            clientType);

        if (created.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(created.Error);
        }

        var application = created.Value;

        var configured = Configure(
            application,
            request.Roles,
            request.GroupClaims ?? GroupClaimModes.None,
            request.ApiScopes,
            request.AllowAccessRequests,
            request.Organizations,
            now);
        if (configured.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(configured.Error);
        }

        ConfigureSignIn(application, request.RequireConsent, request.AllowDeviceFlow, now);

        var oidc = application.ConfigureOidc(request.ApiAudience, request.RequireMultiFactor, request.UseSessionLogout, now);
        if (oidc.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(oidc.Error);
        }

        var approvers = await ConfigureApproversAsync(application, request.AccessRequestApprovers, now, cancellationToken).ConfigureAwait(false);
        if (approvers.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(approvers.Error);
        }

        var webhook = application.SetWebhook(request.WebhookUrl, request.WebhookEvents, now);
        if (webhook.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(webhook.Error);
        }

        if (await ClientIdInUseAsync(application.ClientId, cancellationToken).ConfigureAwait(false))
        {
            return Result<ApplicationSecretDto>.Failure(AccessErrors.ClientIdInUse);
        }

        // The application row and the OpenIddict client commit together or not at all.
        string? secret;
        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            _db.Applications.Add(application);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            secret = await _clients.IssueSecretAsync(application, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        await _audit.RecordAsync(AuditEvent.Succeeded(AccessAuditActions.ApplicationCreated, application.ToAuditSubject()), cancellationToken)
            .ConfigureAwait(false);

        return Result<ApplicationSecretDto>.Success(new ApplicationSecretDto(application.ToDto(0, 0), secret));
    }

    public async Task<Result<ApplicationDto>> UpdateAsync(
        Guid applicationId,
        UpdateApplicationRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<ApplicationDto>.Failure(guard.Error);
        }

        var application = await FindAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Result<ApplicationDto>.Failure(AccessErrors.ApplicationNotFound);
        }

        var now = _clock.UtcNow;
        var previousApproverGroup = application.AccessRequestApproverGroupId;
        var previousAudience = application.ApiAudience;
        var previousMfa = application.RequireMultiFactor;
        var previousSessionLogout = application.UseSessionLogout;
        var rolesBefore = application.Roles.Select(role => (role.Key, role.DisplayName, role.Description)).ToList();

        var updated = application.Update(
            new ApplicationDetails(
                request.DisplayName,
                request.Description,
                request.BaseUrl,
                request.RedirectUris ?? [],
                request.PostLogoutRedirectUris ?? [],
                string.IsNullOrWhiteSpace(request.BackChannelLogoutUri) ? null : request.BackChannelLogoutUri),
            now);

        if (updated.IsFailure)
        {
            return Result<ApplicationDto>.Failure(updated.Error);
        }

        var apiScopesBefore = application.ApiScopes;

        var configured = Configure(
            application,
            request.Roles,
            request.GroupClaims,
            request.ApiScopes,
            request.AllowAccessRequests,
            request.Organizations,
            now);
        if (configured.IsFailure)
        {
            return Result<ApplicationDto>.Failure(configured.Error);
        }

        ConfigureSignIn(application, request.RequireConsent, request.AllowDeviceFlow, now);

        var oidc = application.ConfigureOidc(request.ApiAudience, request.RequireMultiFactor, request.UseSessionLogout, now);
        if (oidc.IsFailure)
        {
            return Result<ApplicationDto>.Failure(oidc.Error);
        }

        var approvers = await ConfigureApproversAsync(application, request.AccessRequestApprovers, now, cancellationToken).ConfigureAwait(false);
        if (approvers.IsFailure)
        {
            return Result<ApplicationDto>.Failure(approvers.Error);
        }

        // Absent leaves the webhook as it is; an empty URL turns it off.
        if (request.WebhookUrl is not null || request.WebhookEvents is not null)
        {
            var webhook = application.SetWebhook(
                request.WebhookUrl ?? application.WebhookUrl,
                request.WebhookEvents ?? application.WebhookEvents,
                now);
            if (webhook.IsFailure)
            {
                return Result<ApplicationDto>.Failure(webhook.Error);
            }
        }

        var audienceChanged = previousAudience != application.ApiAudience;
        var mfaChanged = previousMfa != application.RequireMultiFactor;
        var sessionLogoutChanged = previousSessionLogout != application.UseSessionLogout;

        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            // A role that is gone takes its assignments with it, so it cannot come back to life on the grants
            // if a role with the same key is defined again later.
            if (configured.Value.Count > 0)
            {
                await RemoveRoleAssignmentsAsync(application.Id, configured.Value, cancellationToken).ConfigureAwait(false);
            }

            if (audienceChanged || mfaChanged || sessionLogoutChanged)
            {
                await _clients.RevokeAsync(application.ClientId, userIds: null, cancellationToken).ConfigureAwait(false);
            }

            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await _clients.SyncAsync(application, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        await _logoutOutbox.ForwardStagedAsync(cancellationToken).ConfigureAwait(false);

        // Scopes are what the application's own backend may do, so a change is named in the entry.
        var apiScopesChanged = !apiScopesBefore.SequenceEqual(application.ApiScopes, StringComparer.Ordinal);

        await _audit.RecordAsync(
                AuditEvent.Succeeded(
                    AccessAuditActions.ApplicationUpdated,
                    application.ToAuditSubject(),
                    AccessAudit.Details(
                        ("apiScopes", apiScopesChanged ? AccessAudit.JoinRoles(application.ApiScopes.DefaultIfEmpty("-").ToList()) : null),
                        ("oidcApiAudience", audienceChanged ? application.ApiAudience ?? "-" : null),
                        ("oidcRequireMultiFactor", mfaChanged ? application.RequireMultiFactor.ToString() : null),
                        ("oidcUseSessionLogout", sessionLogoutChanged ? application.UseSessionLogout.ToString() : null),
                        ("approverGroupId", previousApproverGroup != application.AccessRequestApproverGroupId
                            ? application.AccessRequestApproverGroupId?.ToString() ?? "-"
                            : null))),
                cancellationToken)
            .ConfigureAwait(false);

        var rolesAfter = application.Roles.Select(role => (role.Key, role.DisplayName, role.Description)).ToList();
        if (!rolesBefore.OrderBy(role => role.Key, StringComparer.Ordinal).SequenceEqual(rolesAfter.OrderBy(role => role.Key, StringComparer.Ordinal)))
        {
            await _audit.RecordAsync(
                    AuditEvent.Succeeded(
                        AccessAuditActions.ApplicationRolesChanged,
                        application.ToAuditSubject(),
                        AccessAudit.Details(
                            ("roles", AccessAudit.JoinRoles(rolesAfter.Select(role => role.Key).Order(StringComparer.Ordinal).ToList())),
                            ("removed", configured.Value.Count > 0 ? AccessAudit.JoinRoles(configured.Value) : null))),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return Result<ApplicationDto>.Success(await ToDtoAsync(application, cancellationToken).ConfigureAwait(false));
    }

    public async Task<Result<ApplicationSecretDto>> ApproveAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(guard.Error);
        }

        var application = await FindAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Result<ApplicationSecretDto>.Failure(AccessErrors.ApplicationNotFound);
        }

        var approved = application.Approve(_clock.UtcNow);
        if (approved.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(approved.Error);
        }

        string? secret;
        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            secret = await _clients.IssueSecretAsync(application, cancellationToken).ConfigureAwait(false);

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        await _audit.RecordAsync(AuditEvent.Succeeded(AccessAuditActions.ApplicationApproved, application.ToAuditSubject()), cancellationToken)
            .ConfigureAwait(false);

        return Result<ApplicationSecretDto>.Success(
            new ApplicationSecretDto(await ToDtoAsync(application, cancellationToken).ConfigureAwait(false), secret));
    }

    public async Task<Result<ApplicationSecretDto>> RegenerateSecretAsync(
        Guid applicationId,
        RegenerateSecretRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.KeepPreviousHours is < 0 or > RegenerateSecretRequest.MaxKeepPreviousHours)
        {
            return Result<ApplicationSecretDto>.Failure(AccessErrors.SecretOverlapInvalid);
        }

        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<ApplicationSecretDto>.Failure(guard.Error);
        }

        var application = await FindAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Result<ApplicationSecretDto>.Failure(AccessErrors.ApplicationNotFound);
        }

        if (application.Status == ApplicationStatus.Pending)
        {
            return Result<ApplicationSecretDto>.Failure(AccessErrors.ApplicationNotActive);
        }

        if (application.IsPublic)
        {
            return Result<ApplicationSecretDto>.Failure(AccessErrors.PublicClientHasNoSecret);
        }

        var until = request.KeepPreviousHours > 0 ? _clock.UtcNow.AddHours(request.KeepPreviousHours) : (DateTimeOffset?)null;
        var secret = await _clients.ReplaceSecretAsync(application, until, cancellationToken).ConfigureAwait(false);

        await _audit.RecordAsync(
                AuditEvent.Succeeded(
                    AccessAuditActions.ApplicationSecretRegenerated,
                    application.ToAuditSubject(),
                    AccessAudit.Details(("previousValidUntil", until?.ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "revoked"))),
                cancellationToken)
            .ConfigureAwait(false);

        return Result<ApplicationSecretDto>.Success(
            new ApplicationSecretDto(await ToDtoAsync(application, cancellationToken).ConfigureAwait(false), secret, until));
    }

    public async Task<Result<WebhookSecretDto>> GenerateWebhookSecretAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<WebhookSecretDto>.Failure(guard.Error);
        }

        var application = await FindAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Result<WebhookSecretDto>.Failure(AccessErrors.ApplicationNotFound);
        }

        var (secret, protectedSecret) = _webhookSecrets.Generate();
        application.SetWebhookSecret(protectedSecret, _clock.UtcNow);
        await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        await _audit.RecordAsync(
                AuditEvent.Succeeded(AccessAuditActions.ApplicationWebhookSecretGenerated, application.ToAuditSubject()),
                cancellationToken)
            .ConfigureAwait(false);

        return Result<WebhookSecretDto>.Success(new WebhookSecretDto(secret));
    }

    public Task<Result<ApplicationDto>> ApplyManifestAsync(Guid applicationId, CancellationToken cancellationToken) =>
        ChangeAsync(
            applicationId,
            application => application.ApplyAnnouncedManifest(_clock.UtcNow),
            (application, token) => _clients.SyncAsync(application, token),
            AccessAuditActions.ApplicationManifestApplied,
            cancellationToken);

    public Task<Result<ApplicationDto>> DisableAsync(Guid applicationId, CancellationToken cancellationToken) =>
        ChangeAsync(
            applicationId,
            application => application.Disable(_clock.UtcNow),
            (application, token) => _clients.RevokeAsync(application.ClientId, userIds: null, token),
            AccessAuditActions.ApplicationDisabled,
            cancellationToken);

    public Task<Result<ApplicationDto>> EnableAsync(Guid applicationId, CancellationToken cancellationToken) =>
        ChangeAsync(
            applicationId,
            application => application.Enable(_clock.UtcNow),
            afterSave: null,
            AccessAuditActions.ApplicationEnabled,
            cancellationToken);

    public async Task<Result> DeleteAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard;
        }

        var application = await FindAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Result.Failure(AccessErrors.ApplicationNotFound);
        }

        var subject = application.ToAuditSubject();

        await _logoutOutbox.CommitAsync(async () =>
        {
            await _clients.RevokeAsync(application.ClientId, userIds: null, cancellationToken).ConfigureAwait(false);
            await _clients.DeleteAsync(application.ClientId, cancellationToken).ConfigureAwait(false);

            // Grants and roles go with the application through the cascading foreign keys.
            _db.Applications.Remove(application);
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

        }, cancellationToken).ConfigureAwait(false);

        await _audit.RecordAsync(AuditEvent.Succeeded(AccessAuditActions.ApplicationDeleted, subject), cancellationToken)
            .ConfigureAwait(false);

        return Result.Success();
    }

    /// <summary>
    /// Applies the roles, the group claim setting, the API scopes, access requests and the organization mode of a
    /// create or update request. Null leaves each as it is. Returns the keys of the roles that were removed.
    /// </summary>
    /// <summary>Consent and the device flow; null leaves each as it is.</summary>
    private async Task<Result> ConfigureApproversAsync(
        PortalApplication application, AccessRequestApproverSettings? settings, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (settings is null || application.AccessRequestApproverGroupId == settings.GroupId)
        {
            return Result.Success();
        }

        if (!_authorization.IsAdministrator)
        {
            return Result.Failure(AccessErrors.AdministrationForbidden);
        }

        if (settings.GroupId is Guid groupId
            && !await _db.Groups.AnyAsync(group => group.Id == groupId, cancellationToken).ConfigureAwait(false))
        {
            return Result.Failure(AccessErrors.GroupNotFound);
        }

        application.SetAccessRequestApproverGroup(settings.GroupId, now);
        return Result.Success();
    }

    private static void ConfigureSignIn(PortalApplication application, bool? requireConsent, bool? allowDeviceFlow, DateTimeOffset now)
    {
        if (requireConsent is bool consent)
        {
            application.SetConsent(consent, now);
        }

        if (allowDeviceFlow is bool device)
        {
            application.SetDeviceFlow(device, now);
        }
    }

    private static Result<IReadOnlyList<string>> Configure(
        PortalApplication application,
        IReadOnlyList<ApplicationRoleDto>? roles,
        string? groupClaims,
        IReadOnlyList<string>? apiScopes,
        bool? allowAccessRequests,
        string? organizations,
        DateTimeOffset now)
    {
        if (organizations is not null)
        {
            if (AccessMapping.ParseOrganizationMode(organizations) is not { } organizationMode)
            {
                return Result<IReadOnlyList<string>>.Failure(AccessErrors.OrganizationModeInvalid);
            }

            application.SetOrganizationMode(organizationMode, now);
        }

        if (allowAccessRequests is bool allowed)
        {
            application.SetAccessRequests(allowed, now);
        }

        if (apiScopes is not null)
        {
            var scoped = application.SetApiScopes(apiScopes, now);
            if (scoped.IsFailure)
            {
                return Result<IReadOnlyList<string>>.Failure(scoped.Error);
            }
        }

        if (groupClaims is not null)
        {
            if (AccessMapping.ParseGroupClaims(groupClaims) is not { } mode)
            {
                return Result<IReadOnlyList<string>>.Failure(AccessErrors.GroupClaimsInvalid);
            }

            application.SetGroupClaims(mode, now);
        }

        return roles is null
            ? Result<IReadOnlyList<string>>.Success([])
            : application.SetRoles(roles.ToDetails(), now);
    }

    /// <summary>Strips removed role keys from every grant on the application.</summary>
    private async Task RemoveRoleAssignmentsAsync(Guid applicationId, IReadOnlyList<string> removed, CancellationToken cancellationToken)
    {
        var userGrants = await _db.UserGrants
            .Where(grant => grant.ApplicationId == applicationId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var grant in userGrants)
        {
            grant.SetRoles(grant.Roles.Except(removed, StringComparer.Ordinal));
        }

        var groupGrants = await _db.GroupGrants
            .Where(grant => grant.ApplicationId == applicationId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        foreach (var grant in groupGrants)
        {
            grant.SetRoles(grant.Roles.Except(removed, StringComparer.Ordinal));
        }

        // And from what members hold in it within their organizations.
        var organizationRoles = await _db.OrganizationMemberRoles
            .Where(role => role.ApplicationId == applicationId && removed.Contains(role.Role))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        _db.OrganizationMemberRoles.RemoveRange(organizationRoles);
    }

    /// <summary>
    /// Loads, mutates through the domain, saves, then runs the OpenIddict side effect. A rejected mutation
    /// leaves both stores untouched. The change is audited once it is committed.
    /// </summary>
    private async Task<Result<ApplicationDto>> ChangeAsync(
        Guid applicationId,
        Func<PortalApplication, Result> mutate,
        Func<PortalApplication, CancellationToken, Task>? afterSave,
        string auditAction,
        CancellationToken cancellationToken)
    {
        var guard = await _authorization.EnsureCanAsync(AccessOperation.ManageApplications, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<ApplicationDto>.Failure(guard.Error);
        }

        var application = await FindAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Result<ApplicationDto>.Failure(AccessErrors.ApplicationNotFound);
        }

        var changed = mutate(application);
        if (changed.IsFailure)
        {
            return Result<ApplicationDto>.Failure(changed.Error);
        }

        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);

            if (afterSave is not null)
            {
                await afterSave(application, cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        await _logoutOutbox.ForwardStagedAsync(cancellationToken).ConfigureAwait(false);
        await _audit.RecordAsync(AuditEvent.Succeeded(auditAction, application.ToAuditSubject()), cancellationToken).ConfigureAwait(false);

        return Result<ApplicationDto>.Success(await ToDtoAsync(application, cancellationToken).ConfigureAwait(false));
    }

    private Task<PortalApplication?> FindAsync(Guid applicationId, CancellationToken cancellationToken) =>
        _db.Applications.SingleOrDefaultAsync(application => application.Id == applicationId, cancellationToken);

    private Task<bool> ClientIdInUseAsync(string clientId, CancellationToken cancellationToken) =>
        _db.Applications.AnyAsync(application => application.ClientId == clientId, cancellationToken);

    private async Task<ApplicationDto> ToDtoAsync(PortalApplication application, CancellationToken cancellationToken)
    {
        var users = await _db.UserGrants
            .CountAsync(grant => grant.ApplicationId == application.Id, cancellationToken)
            .ConfigureAwait(false);

        var groups = await _db.GroupGrants
            .CountAsync(grant => grant.ApplicationId == application.Id, cancellationToken)
            .ConfigureAwait(false);

        return application.ToDto(users, groups);
    }
}
