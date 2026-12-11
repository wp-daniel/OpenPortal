using OpenPortal.SharedKernel.Results;
using OpenPortal.SharedKernel.Text;

namespace OpenPortal.Access.Domain.Applications;

/// <summary>Where an application is in its lifecycle. Only <see cref="Active"/> applications can sign users in.</summary>
public enum ApplicationStatus
{
    /// <summary>Announced itself but has not been approved by an administrator yet.</summary>
    Pending = 0,

    /// <summary>Approved: users with access can sign in to it.</summary>
    Active = 1,

    /// <summary>Switched off by an administrator. Its grants are kept so it can be re-enabled.</summary>
    Disabled = 2,
}

/// <summary>
/// Whether an application serves several organizations (tenants) and needs to know which one the user signs in for.
/// </summary>
public enum OrganizationMode
{
    /// <summary>The application is told nothing about organizations.</summary>
    None = 0,

    /// <summary>Tokens name the organization the user signs in for, when they belong to one.</summary>
    Optional = 1,

    /// <summary>Only members of an organization may sign in, and tokens always name the organization.</summary>
    Required = 2,
}

/// <summary>Whether the application can keep a secret.</summary>
public enum ApplicationClientType
{
    /// <summary>A server-side application with a client secret (the default).</summary>
    Confidential = 0,

    /// <summary>
    /// A single-page, mobile or desktop application that cannot keep a secret: it proves itself with PKCE alone and
    /// gets no application API scopes.
    /// </summary>
    Public = 1,
}

/// <summary>How the application came to be known to the portal.</summary>
public enum ApplicationSource
{
    /// <summary>Registered by an administrator.</summary>
    Manual = 0,

    /// <summary>Announced itself through the provisioning endpoint.</summary>
    Announced = 1,
}

/// <summary>
/// An application that signs its users in through the portal.
/// <para>
/// The <see cref="ClientId"/> is the OpenID Connect client identifier and never changes once registered,
/// because every deployed copy of the application is configured with it. Redirect URIs are part of the
/// security boundary: an application announcing itself can only <em>propose</em> new ones
/// (<see cref="AnnouncedRedirectUris"/>); an administrator decides whether they apply.
/// </para>
/// </summary>
public sealed class PortalApplication
{
    public const int ClientIdMaxLength = 64;
    public const int DisplayNameMaxLength = 120;
    public const int DescriptionMaxLength = 500;
    public const int UrlMaxLength = 512;
    public const int VersionMaxLength = 64;
    public const int MaxRedirectUris = 10;
    public const int MaxRoles = 50;

    private readonly List<ApplicationRole> _roles = [];

    // Required by EF Core.
    private PortalApplication()
    {
    }

    private PortalApplication(Guid id, string clientId, ApplicationSource source, ApplicationStatus status, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfEqual(Guid.Empty, id);

        Id = id;
        ClientId = clientId;
        Source = source;
        Status = status;
        CreatedAtUtc = now;
    }

    public Guid Id { get; private set; }

    /// <summary>OpenID Connect client identifier: lower-case slug, unique, immutable.</summary>
    public string ClientId { get; private set; } = string.Empty;

    public string DisplayName { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary>Where users open the application, shown on their launchpad.</summary>
    public string BaseUrl { get; private set; } = string.Empty;

    public IReadOnlyList<string> RedirectUris { get; private set; } = [];

    public IReadOnlyList<string> PostLogoutRedirectUris { get; private set; } = [];

    /// <summary>
    /// Where the portal posts a logout token (OpenID Connect Back-Channel Logout) when a user signs out of the
    /// portal, so the application ends its own session too. Null: the application is not told.
    /// </summary>
    public string? BackChannelLogoutUri { get; private set; }

    /// <summary>The back-channel logout URI the application last proposed. Applied only by an administrator.</summary>
    public string? AnnouncedBackChannelLogoutUri { get; private set; }

    /// <summary>The application explicitly proposed removing the back-channel logout endpoint.</summary>
    public bool AnnouncedBackChannelLogoutRemoval { get; private set; }

    /// <summary>Confidential (with a secret) or public (PKCE only). Chosen at registration, never changed.</summary>
    public ApplicationClientType ClientType { get; private set; }

    public bool IsPublic => ClientType == ApplicationClientType.Public;

    /// <summary>Where the portal posts the events the application subscribed to; null: no webhook.</summary>
    public string? WebhookUrl { get; private set; }

    /// <summary>The events posted to <see cref="WebhookUrl"/> (<see cref="WebhookEventTypes"/>).</summary>
    public IReadOnlyList<string> WebhookEvents { get; private set; } = [];

    /// <summary>The webhook signing secret as encrypted by the infrastructure; null until one is generated.</summary>
    public string? ProtectedWebhookSecret { get; private set; }

    /// <summary>Whether the application receives <paramref name="eventType"/>: a URL, a secret and the subscription.</summary>
    public bool ReceivesWebhook(string eventType) =>
        WebhookUrl is not null
        && ProtectedWebhookSecret is not null
        && (eventType == WebhookEventTypes.Test || WebhookEvents.Contains(eventType, StringComparer.Ordinal));

    public ApplicationStatus Status { get; private set; }

    public ApplicationSource Source { get; private set; }

    /// <summary>Version string the application last reported, if it announces itself.</summary>
    public string? Version { get; private set; }

    /// <summary>Redirect URIs the application last proposed. Applied only by an administrator.</summary>
    public IReadOnlyList<string> AnnouncedRedirectUris { get; private set; } = [];

    /// <summary>Post-logout redirect URIs the application last proposed.</summary>
    public IReadOnlyList<string> AnnouncedPostLogoutRedirectUris { get; private set; } = [];

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    /// <summary>When the application last announced itself; null for an application that never does.</summary>
    public DateTimeOffset? LastSeenAtUtc { get; private set; }

    /// <summary>The roles this application understands, assigned to users and groups on their grants.</summary>
    public IReadOnlyList<ApplicationRole> Roles => _roles;

    /// <summary>Which of the user's groups the application receives in the <c>groups</c> claim.</summary>
    public GroupClaimMode GroupClaims { get; private set; }

    /// <summary>
    /// The application API scopes (<see cref="ApplicationApiScopes"/>) its backend may request with client
    /// credentials. Empty, the default, means the application cannot obtain a token of its own.
    /// </summary>
    public IReadOnlyList<string> ApiScopes { get; private set; } = [];

    /// <summary>
    /// Whether users who cannot open the application see it in their catalog and may ask for it. Off by default:
    /// an application is invisible to whoever has not been given it.
    /// </summary>
    public bool AllowAccessRequests { get; private set; }

    public Guid? AccessRequestApproverGroupId { get; private set; }

    public void SetAccessRequestApproverGroup(Guid? groupId, DateTimeOffset now)
    {
        if (AccessRequestApproverGroupId != groupId)
        {
            AccessRequestApproverGroupId = groupId;
            UpdatedAtUtc = now;
        }
    }

    /// <summary>
    /// Whether a user is asked to agree to what the application receives (the scopes) the first time it signs them in.
    /// Off for the organization's own applications; on for a third party's.
    /// </summary>
    public bool RequireConsent { get; private set; }

    /// <summary>
    /// Whether the application may sign people in with the device flow (RFC 8628): a command-line tool or a TV shows a
    /// code, and the person approves it in a browser.
    /// </summary>
    public bool AllowDeviceFlow { get; private set; }

    public const int ApiAudienceMaxLength = 256;

    public string? ApiAudience { get; private set; }

    public bool RequireMultiFactor { get; private set; }

    public bool UseSessionLogout { get; private set; }

    /// <summary>Updates the application policy. Omitted values keep their current settings.</summary>
    public Result ConfigureOidc(string? apiAudience, bool? requireMultiFactor, bool? useSessionLogout, DateTimeOffset now)
    {
        var audience = apiAudience is null ? ApiAudience : TextRules.Normalise(apiAudience);
        if (audience is not null && (audience.Length > ApiAudienceMaxLength || audience.Any(character => char.IsWhiteSpace(character) || char.IsControl(character))
            || audience.StartsWith("urn:openportal:", StringComparison.OrdinalIgnoreCase)))
        {
            return Result.Failure(AccessErrors.ApplicationAudienceInvalid);
        }

        if (useSessionLogout is true && BackChannelLogoutUri is null)
        {
            return Result.Failure(AccessErrors.SessionLogoutNeedsBackChannel);
        }

        var mfa = requireMultiFactor ?? RequireMultiFactor;
        var sessionLogout = BackChannelLogoutUri is not null && (useSessionLogout ?? UseSessionLogout);
        if (audience != ApiAudience || mfa != RequireMultiFactor || sessionLogout != UseSessionLogout)
        {
            ApiAudience = audience;
            RequireMultiFactor = mfa;
            UseSessionLogout = sessionLogout;
            UpdatedAtUtc = now;
        }

        return Result.Success();
    }

    /// <summary>Asks users to agree before the application's first sign-in, or stops asking.</summary>
    public void SetConsent(bool required, DateTimeOffset now)
    {
        if (RequireConsent != required)
        {
            RequireConsent = required;
            UpdatedAtUtc = now;
        }
    }

    /// <summary>Allows or stops the device flow.</summary>
    public void SetDeviceFlow(bool allowed, DateTimeOffset now)
    {
        if (AllowDeviceFlow != allowed)
        {
            AllowDeviceFlow = allowed;
            UpdatedAtUtc = now;
        }
    }

    /// <summary>Whether the application is told the user's organization, and whether it needs one.</summary>
    public OrganizationMode Organizations { get; private set; }

    /// <summary>
    /// True when the application has proposed redirect URIs that differ from the ones in force, so an
    /// administrator should review them.
    /// </summary>
    public bool HasManifestChanges =>
        Status != ApplicationStatus.Pending
        && (((AnnouncedRedirectUris.Count > 0 || AnnouncedPostLogoutRedirectUris.Count > 0)
                && (!AnnouncedRedirectUris.SequenceEqual(RedirectUris, StringComparer.Ordinal)
                    || !AnnouncedPostLogoutRedirectUris.SequenceEqual(PostLogoutRedirectUris, StringComparer.Ordinal)))
            || ((AnnouncedBackChannelLogoutUri is not null || AnnouncedBackChannelLogoutRemoval)
                && !string.Equals(AnnouncedBackChannelLogoutUri, BackChannelLogoutUri, StringComparison.Ordinal)));

    /// <summary>Registers an application on an administrator's behalf. It is active immediately.</summary>
    public static Result<PortalApplication> CreateManual(
        Guid id,
        string? clientId,
        ApplicationDetails details,
        DateTimeOffset now,
        ApplicationClientType clientType = ApplicationClientType.Confidential)
    {
        ArgumentNullException.ThrowIfNull(details);

        if (!Enum.IsDefined(clientType))
        {
            return Result<PortalApplication>.Failure(AccessErrors.ClientTypeInvalid);
        }

        var validatedClientId = ValidateClientId(clientId);
        if (validatedClientId.IsFailure)
        {
            return Result<PortalApplication>.Failure(validatedClientId.Error);
        }

        var validated = ValidateDetails(details);
        if (validated.IsFailure)
        {
            return Result<PortalApplication>.Failure(validated.Error);
        }

        var application = new PortalApplication(id, validatedClientId.Value, ApplicationSource.Manual, ApplicationStatus.Active, now)
        {
            ClientType = clientType,
        };
        application.Apply(validated.Value);

        return Result<PortalApplication>.Success(application);
    }

    /// <summary>Records an application that announced itself. It waits for an administrator's approval.</summary>
    public static Result<PortalApplication> CreateAnnounced(
        Guid id,
        string? clientId,
        ApplicationDetails details,
        string? version,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(details);

        var validatedClientId = ValidateClientId(clientId);
        if (validatedClientId.IsFailure)
        {
            return Result<PortalApplication>.Failure(validatedClientId.Error);
        }

        var validated = ValidateDetails(details);
        if (validated.IsFailure)
        {
            return Result<PortalApplication>.Failure(validated.Error);
        }

        var validatedVersion = ValidateVersion(version);
        if (validatedVersion.IsFailure)
        {
            return Result<PortalApplication>.Failure(validatedVersion.Error);
        }

        var application = new PortalApplication(id, validatedClientId.Value, ApplicationSource.Announced, ApplicationStatus.Pending, now)
        {
            Version = validatedVersion.Value,
            LastSeenAtUtc = now,
            AnnouncedRedirectUris = validated.Value.RedirectUris,
            AnnouncedPostLogoutRedirectUris = validated.Value.PostLogoutRedirectUris,
            AnnouncedBackChannelLogoutUri = validated.Value.BackChannelLogoutUri,
        };
        application.Apply(validated.Value);

        return Result<PortalApplication>.Success(application);
    }

    /// <summary>Applies an administrator's edit. The client id cannot change.</summary>
    public Result Update(ApplicationDetails details, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(details);

        var validated = ValidateDetails(details);
        if (validated.IsFailure)
        {
            return Result.Failure(validated.Error);
        }

        Apply(validated.Value);
        UpdatedAtUtc = now;

        return Result.Success();
    }

    /// <summary>
    /// Records an announcement from a running copy of the application.
    /// <para>
    /// A pending application takes the announced details as they are, since nothing can sign in to it yet.
    /// An approved one only refreshes its heartbeat and version and keeps the proposal aside, because
    /// accepting new redirect URIs on the application's word would let whoever holds the provisioning key
    /// redirect sign-ins anywhere.
    /// </para>
    /// </summary>
    public Result RecordAnnouncement(ApplicationDetails details, string? version, DateTimeOffset now, bool removeBackChannelLogoutUri = false)
    {
        ArgumentNullException.ThrowIfNull(details);

        var validated = ValidateDetails(details);
        if (validated.IsFailure)
        {
            return Result.Failure(validated.Error);
        }

        var validatedVersion = ValidateVersion(version);
        if (validatedVersion.IsFailure)
        {
            return Result.Failure(validatedVersion.Error);
        }

        var proposedBackChannel = validated.Value.BackChannelLogoutUri is not null || removeBackChannelLogoutUri;
        if (Status == ApplicationStatus.Pending)
        {
            Apply(proposedBackChannel ? validated.Value : validated.Value with { BackChannelLogoutUri = BackChannelLogoutUri });
        }

        AnnouncedRedirectUris = validated.Value.RedirectUris;
        AnnouncedPostLogoutRedirectUris = validated.Value.PostLogoutRedirectUris;
        if (proposedBackChannel)
        {
            AnnouncedBackChannelLogoutUri = validated.Value.BackChannelLogoutUri;
            AnnouncedBackChannelLogoutRemoval = AnnouncedBackChannelLogoutUri is null;
        }
        Version = validatedVersion.Value;
        LastSeenAtUtc = now;

        return Result.Success();
    }

    /// <summary>
    /// Takes in the roles a running copy of the application declared.
    /// <para>
    /// A pending application takes them as they are. An approved one only gains the roles it did not have:
    /// unlike a redirect URI, a new role grants nothing until an administrator assigns it, so there is no
    /// reason to hold it back; but renaming or removing roles stays with the administrators, who may have
    /// assigned them.
    /// </para>
    /// </summary>
    public Result RecordAnnouncedRoles(IEnumerable<ApplicationRoleDetails> roles)
    {
        var validated = ValidateRoles(roles);
        if (validated.IsFailure)
        {
            return Result.Failure(validated.Error);
        }

        if (Status == ApplicationStatus.Pending)
        {
            ReplaceRoles(validated.Value);
            return Result.Success();
        }

        foreach (var role in validated.Value.Where(role => !HasRole(role.Key)))
        {
            if (_roles.Count >= MaxRoles)
            {
                break;
            }

            _roles.Add(new ApplicationRole(Id, role.Key!, role.DisplayName!, role.Description));
        }

        return Result.Success();
    }

    /// <summary>
    /// Replaces the roles with <paramref name="roles"/>, matched by key: existing ones are renamed, missing
    /// ones removed, new ones added. Returns the keys that were removed, so their assignments can go too.
    /// </summary>
    public Result<IReadOnlyList<string>> SetRoles(IEnumerable<ApplicationRoleDetails> roles, DateTimeOffset now)
    {
        var validated = ValidateRoles(roles);
        if (validated.IsFailure)
        {
            return Result<IReadOnlyList<string>>.Failure(validated.Error);
        }

        var (removed, changed) = ReplaceRoles(validated.Value);
        if (changed)
        {
            UpdatedAtUtc = now;
        }

        return Result<IReadOnlyList<string>>.Success(removed);
    }

    /// <summary>Chooses which groups the application receives in the <c>groups</c> claim.</summary>
    public void SetGroupClaims(GroupClaimMode mode, DateTimeOffset now)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }

        if (GroupClaims != mode)
        {
            GroupClaims = mode;
            UpdatedAtUtc = now;
        }
    }

    /// <summary>
    /// Chooses what the application's backend may do with a token of its own. Creating users implies managing
    /// access, because an account the application created is useless to it until it is granted.
    /// </summary>
    public Result SetApiScopes(IEnumerable<string>? scopes, DateTimeOffset now)
    {
        var wanted = new HashSet<string>(StringComparer.Ordinal);

        foreach (var scope in scopes ?? [])
        {
            var normalised = TextRules.Normalise(scope)?.ToLowerInvariant();
            if (normalised is null)
            {
                continue;
            }

            if (!ApplicationApiScopes.IsKnown(normalised))
            {
                return Result.Failure(AccessErrors.ApiScopeInvalid);
            }

            wanted.Add(normalised);
        }

        // A public client has no secret to prove itself with, so it can never hold a token of its own.
        if (wanted.Count > 0 && IsPublic)
        {
            return Result.Failure(AccessErrors.ApiScopesNeedConfidentialClient);
        }

        if (wanted.Contains(ApplicationApiScopes.UsersCreate) && !wanted.Contains(ApplicationApiScopes.AccessManage))
        {
            return Result.Failure(AccessErrors.ApiScopeRequiresAccessManage);
        }

        var ordered = ApplicationApiScopes.All.Where(wanted.Contains).ToList();
        if (!ordered.SequenceEqual(ApiScopes, StringComparer.Ordinal))
        {
            ApiScopes = ordered;
            UpdatedAtUtc = now;
        }

        return Result.Success();
    }

    /// <summary>
    /// Sets where the application's webhook is and which events it receives. An empty URL turns it off (the secret is
    /// kept, so turning it back on needs no new one).
    /// </summary>
    public Result SetWebhook(string? url, IEnumerable<string>? events, DateTimeOffset now)
    {
        var trimmed = TextRules.Normalise(url);
        string? validated = null;

        if (trimmed is not null)
        {
            var checkedUrl = ValidateRedirectUris([trimmed]);
            if (checkedUrl.IsFailure)
            {
                return Result.Failure(AccessErrors.WebhookUrlInvalid);
            }

            validated = checkedUrl.Value[0];
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in events ?? [])
        {
            var normalised = TextRules.Normalise(type)?.ToLowerInvariant();
            if (normalised is null)
            {
                continue;
            }

            if (!WebhookEventTypes.IsKnown(normalised))
            {
                return Result.Failure(AccessErrors.WebhookEventInvalid);
            }

            wanted.Add(normalised);
        }

        var ordered = WebhookEventTypes.All.Where(wanted.Contains).ToList();

        if (!string.Equals(WebhookUrl, validated, StringComparison.Ordinal) || !ordered.SequenceEqual(WebhookEvents, StringComparer.Ordinal))
        {
            WebhookUrl = validated;
            WebhookEvents = ordered;
            UpdatedAtUtc = now;
        }

        return Result.Success();
    }

    /// <summary>Stores a new webhook secret (already encrypted by the infrastructure).</summary>
    public void SetWebhookSecret(string protectedSecret, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(protectedSecret);

        ProtectedWebhookSecret = protectedSecret;
        UpdatedAtUtc = now;
    }

    /// <summary>Chooses whether the application works per organization.</summary>
    public void SetOrganizationMode(OrganizationMode mode, DateTimeOffset now)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, null);
        }

        if (Organizations != mode)
        {
            Organizations = mode;
            UpdatedAtUtc = now;
        }
    }

    /// <summary>Lets users who cannot open the application ask for it, or stops new requests.</summary>
    public void SetAccessRequests(bool allowed, DateTimeOffset now)
    {
        if (AllowAccessRequests != allowed)
        {
            AllowAccessRequests = allowed;
            UpdatedAtUtc = now;
        }
    }

    public bool HasApiScope(string? scope) =>
        scope is not null && ApiScopes.Contains(scope, StringComparer.Ordinal);

    public bool HasRole(string? key) =>
        key is not null && _roles.Any(role => string.Equals(role.Key, key, StringComparison.Ordinal));

    private (IReadOnlyList<string> Removed, bool Changed) ReplaceRoles(IReadOnlyList<ApplicationRoleDetails> roles)
    {
        var wanted = roles.ToDictionary(role => role.Key!, StringComparer.Ordinal);
        var removed = _roles.Where(role => !wanted.ContainsKey(role.Key)).ToList();
        var changed = removed.Count > 0;

        foreach (var role in removed)
        {
            _roles.Remove(role);
        }

        foreach (var role in roles)
        {
            var existing = _roles.FirstOrDefault(candidate => candidate.Key == role.Key);
            if (existing is null)
            {
                _roles.Add(new ApplicationRole(Id, role.Key!, role.DisplayName!, role.Description));
                changed = true;
            }
            else
            {
                changed |= existing.Rename(role.DisplayName!, role.Description);
            }
        }

        return (removed.Select(role => role.Key).ToList(), changed);
    }

    private static Result<IReadOnlyList<ApplicationRoleDetails>> ValidateRoles(IEnumerable<ApplicationRoleDetails> roles)
    {
        ArgumentNullException.ThrowIfNull(roles);

        var validated = new List<ApplicationRoleDetails>();

        foreach (var role in roles)
        {
            var checkedRole = ApplicationRole.Validate(role);
            if (checkedRole.IsFailure)
            {
                return Result<IReadOnlyList<ApplicationRoleDetails>>.Failure(checkedRole.Error);
            }

            if (validated.Any(candidate => candidate.Key == checkedRole.Value.Key))
            {
                return Result<IReadOnlyList<ApplicationRoleDetails>>.Failure(AccessErrors.RoleKeyDuplicate);
            }

            validated.Add(checkedRole.Value);
        }

        return validated.Count > MaxRoles
            ? Result<IReadOnlyList<ApplicationRoleDetails>>.Failure(AccessErrors.TooManyRoles)
            : Result<IReadOnlyList<ApplicationRoleDetails>>.Success(validated);
    }

    /// <summary>Adopts the redirect URIs the application last proposed.</summary>
    public Result ApplyAnnouncedManifest(DateTimeOffset now)
    {
        if (!HasManifestChanges)
        {
            return Result.Failure(AccessErrors.NoManifestChanges);
        }

        if (AnnouncedRedirectUris.Count > 0 || AnnouncedPostLogoutRedirectUris.Count > 0)
        {
            RedirectUris = AnnouncedRedirectUris;
            PostLogoutRedirectUris = AnnouncedPostLogoutRedirectUris;
        }

        if (AnnouncedBackChannelLogoutRemoval)
        {
            BackChannelLogoutUri = null;
            UseSessionLogout = false;
        }
        else if (AnnouncedBackChannelLogoutUri is not null)
        {
            BackChannelLogoutUri = AnnouncedBackChannelLogoutUri;
        }
        UpdatedAtUtc = now;

        return Result.Success();
    }

    public Result Approve(DateTimeOffset now)
    {
        if (Status != ApplicationStatus.Pending)
        {
            return Result.Failure(AccessErrors.ApplicationNotPending);
        }

        Status = ApplicationStatus.Active;
        UpdatedAtUtc = now;

        return Result.Success();
    }

    public Result Disable(DateTimeOffset now)
    {
        if (Status != ApplicationStatus.Active)
        {
            return Result.Failure(AccessErrors.ApplicationNotActive);
        }

        Status = ApplicationStatus.Disabled;
        UpdatedAtUtc = now;

        return Result.Success();
    }

    public Result Enable(DateTimeOffset now)
    {
        if (Status != ApplicationStatus.Disabled)
        {
            return Result.Failure(AccessErrors.ApplicationNotDisabled);
        }

        Status = ApplicationStatus.Active;
        UpdatedAtUtc = now;

        return Result.Success();
    }

    /// <summary>Stores a field set that <see cref="ValidateDetails"/> has already normalised.</summary>
    private void Apply(ApplicationDetails details)
    {
        DisplayName = details.DisplayName!;
        Description = details.Description;
        BaseUrl = details.BaseUrl!;
        RedirectUris = details.RedirectUris;
        PostLogoutRedirectUris = details.PostLogoutRedirectUris;
        BackChannelLogoutUri = details.BackChannelLogoutUri;
    }

    /// <summary>Validates and normalises a client id without needing an instance.</summary>
    public static Result<string> ValidateClientId(string? clientId)
    {
        var trimmed = TextRules.Normalise(clientId);
        if (trimmed is null)
        {
            return Result<string>.Failure(AccessErrors.ClientIdRequired);
        }

        if (trimmed.Length > ClientIdMaxLength)
        {
            return Result<string>.Failure(AccessErrors.ClientIdTooLong);
        }

        return TextRules.TryNormaliseSlug(trimmed, out var normalised)
            ? Result<string>.Success(normalised)
            : Result<string>.Failure(AccessErrors.ClientIdInvalid);
    }

    /// <summary>
    /// Validates the editable field set as a whole, returning the normalised copy that will be stored.
    /// </summary>
    public static Result<ApplicationDetails> ValidateDetails(ApplicationDetails details)
    {
        ArgumentNullException.ThrowIfNull(details);

        var displayName = TextRules.Normalise(details.DisplayName);
        if (displayName is null)
        {
            return Result<ApplicationDetails>.Failure(AccessErrors.ApplicationNameRequired);
        }

        if (displayName.Length > DisplayNameMaxLength)
        {
            return Result<ApplicationDetails>.Failure(AccessErrors.ApplicationNameTooLong);
        }

        var description = TextRules.Normalise(details.Description);
        if (description?.Length > DescriptionMaxLength)
        {
            return Result<ApplicationDetails>.Failure(AccessErrors.ApplicationDescriptionTooLong);
        }

        var baseUrl = TextRules.Normalise(details.BaseUrl);
        if (baseUrl is null || baseUrl.Length > UrlMaxLength || !TextRules.IsHttpUrl(baseUrl))
        {
            return Result<ApplicationDetails>.Failure(AccessErrors.BaseUrlInvalid);
        }

        var redirectUris = ValidateRedirectUris(details.RedirectUris);
        if (redirectUris.IsFailure)
        {
            return Result<ApplicationDetails>.Failure(redirectUris.Error);
        }

        if (redirectUris.Value.Count == 0)
        {
            return Result<ApplicationDetails>.Failure(AccessErrors.RedirectUriRequired);
        }

        var postLogoutRedirectUris = ValidateRedirectUris(details.PostLogoutRedirectUris);
        if (postLogoutRedirectUris.IsFailure)
        {
            return Result<ApplicationDetails>.Failure(postLogoutRedirectUris.Error);
        }

        var backChannel = ValidateRedirectUris(details.BackChannelLogoutUri is null ? [] : [details.BackChannelLogoutUri]);
        if (backChannel.IsFailure)
        {
            return Result<ApplicationDetails>.Failure(AccessErrors.BackChannelLogoutUriInvalid);
        }

        return Result<ApplicationDetails>.Success(new ApplicationDetails(
            displayName,
            description,
            baseUrl,
            redirectUris.Value,
            postLogoutRedirectUris.Value,
            backChannel.Value.Count > 0 ? backChannel.Value[0] : null));
    }

    /// <summary>
    /// Absolute https URIs without a fragment, de-duplicated in order. Plain http is accepted for loopback
    /// hosts only, so an application can be developed locally without a certificate.
    /// </summary>
    private static Result<IReadOnlyList<string>> ValidateRedirectUris(IEnumerable<string>? uris)
    {
        var normalised = new List<string>();

        foreach (var value in uris ?? [])
        {
            var trimmed = TextRules.Normalise(value);
            if (trimmed is null)
            {
                continue;
            }

            if (trimmed.Length > UrlMaxLength
                || !Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
                || !string.IsNullOrEmpty(uri.Fragment)
                || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            {
                return Result<IReadOnlyList<string>>.Failure(AccessErrors.RedirectUriInvalid);
            }

            if (!normalised.Contains(trimmed, StringComparer.Ordinal))
            {
                normalised.Add(trimmed);
            }
        }

        return normalised.Count > MaxRedirectUris
            ? Result<IReadOnlyList<string>>.Failure(AccessErrors.TooManyRedirectUris)
            : Result<IReadOnlyList<string>>.Success(normalised);
    }

    private static Result<string?> ValidateVersion(string? version)
    {
        var trimmed = TextRules.Normalise(version);

        return trimmed?.Length > VersionMaxLength
            ? Result<string?>.Failure(AccessErrors.VersionTooLong)
            : Result<string?>.Success(trimmed);
    }
}

/// <summary>The fields of an application that an administrator edits and an announcement proposes.</summary>
/// <param name="DisplayName">Name shown to users and administrators.</param>
/// <param name="Description">Optional one-line description for the launchpad.</param>
/// <param name="BaseUrl">Where users open the application.</param>
/// <param name="RedirectUris">Sign-in callback URIs. At least one is required.</param>
/// <param name="PostLogoutRedirectUris">Where the portal may send users after signing out.</param>
/// <param name="BackChannelLogoutUri">Where the portal posts logout tokens; null when the application wants none.</param>
public sealed record ApplicationDetails(
    string? DisplayName,
    string? Description,
    string? BaseUrl,
    IReadOnlyList<string> RedirectUris,
    IReadOnlyList<string> PostLogoutRedirectUris,
    string? BackChannelLogoutUri = null);
