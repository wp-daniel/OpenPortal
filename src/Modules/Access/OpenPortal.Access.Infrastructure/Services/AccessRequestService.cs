using Microsoft.EntityFrameworkCore;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Application.Auditing;
using OpenPortal.Access.Application.Contracts;
using OpenPortal.Access.Application.Notifications;
using OpenPortal.Access.Domain;
using OpenPortal.Access.Domain.Applications;
using OpenPortal.Access.Domain.Requests;
using OpenPortal.Access.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Auditing;
using OpenPortal.SharedKernel.Notifications;
using OpenPortal.SharedKernel.Paging;
using OpenPortal.SharedKernel.Results;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Access.Infrastructure.Services;

/// <summary>
/// Users asking for applications or renewals and reviewers deciding. Approval uses ordinary personal grants.
/// </summary>
internal sealed class AccessRequestService : IAccessRequestService
{
    private readonly AccessDbContext _db;
    private readonly AccessQueries _access;
    private readonly UserGrantOperations _grants;
    private readonly GroupGraph _graph;
    private readonly IAccessCaller _caller;
    private readonly IAccessAdminAuthorization _authorization;
    private readonly IUserDirectory _directory;
    private readonly IClock _clock;
    private readonly IAuditTrail _audit;
    private readonly INotifier _notifier;

    public AccessRequestService(
        AccessDbContext db,
        AccessQueries access,
        UserGrantOperations grants,
        GroupGraph graph,
        IAccessCaller caller,
        IAccessAdminAuthorization authorization,
        IUserDirectory directory,
        IClock clock,
        IAuditTrail audit,
        INotifier notifier)
    {
        _db = db;
        _access = access;
        _grants = grants;
        _graph = graph;
        _caller = caller;
        _authorization = authorization;
        _directory = directory;
        _clock = clock;
        _audit = audit;
        _notifier = notifier;
    }

    // -----------------------------------------------------------------------
    // The requester's side.
    // -----------------------------------------------------------------------

    public async Task<Result<IReadOnlyList<RequestableApplicationDto>>> GetCatalogAsync(CancellationToken cancellationToken)
    {
        if (_caller.UserId is not Guid userId)
        {
            return Result<IReadOnlyList<RequestableApplicationDto>>.Failure(AccessErrors.SignInRequired);
        }

        var granted = await _access.GrantedApplicationIdsAsync(userId, cancellationToken).ConfigureAwait(false);

        var applications = await _db.Applications
            .AsNoTracking()
            .Where(application => application.Status == ApplicationStatus.Active && application.AllowAccessRequests)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var requestable = applications.Where(application => !granted.Contains(application.Id)).ToList();
        var ids = requestable.Select(application => application.Id).ToArray();

        var requests = await _db.AccessRequests
            .AsNoTracking()
            .Where(request => request.UserId == userId && ids.Contains(request.ApplicationId))
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var latest = requests
            .GroupBy(request => request.ApplicationId)
            .ToDictionary(group => group.Key, group => group.MaxBy(request => request.CreatedAtUtc)!);

        IReadOnlyList<RequestableApplicationDto> catalog = requestable
            .OrderBy(application => application.DisplayName, StringComparer.OrdinalIgnoreCase)
            .Select(application => new RequestableApplicationDto(
                application.Id,
                application.ClientId,
                application.DisplayName,
                application.Description,
                latest.TryGetValue(application.Id, out var request) ? request.ToMine(application.DisplayName) : null))
            .ToList();

        return Result<IReadOnlyList<RequestableApplicationDto>>.Success(catalog);
    }

    public async Task<Result<IReadOnlyList<MyAccessRequestDto>>> ListMineAsync(CancellationToken cancellationToken)
    {
        if (_caller.UserId is not Guid userId)
        {
            return Result<IReadOnlyList<MyAccessRequestDto>>.Failure(AccessErrors.SignInRequired);
        }

        var rows = await _db.AccessRequests
            .AsNoTracking()
            .Where(request => request.UserId == userId)
            .Join(_db.Applications, request => request.ApplicationId, application => application.Id, (request, application) => new { request, application.DisplayName })
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        IReadOnlyList<MyAccessRequestDto> mine = rows
            .OrderByDescending(row => row.request.CreatedAtUtc)
            .Select(row => row.request.ToMine(row.DisplayName))
            .ToList();

        return Result<IReadOnlyList<MyAccessRequestDto>>.Success(mine);
    }

    public async Task<Result<MyAccessRequestDto>> SubmitAsync(SubmitAccessRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (_caller.UserId is not Guid userId)
        {
            return Result<MyAccessRequestDto>.Failure(AccessErrors.SignInRequired);
        }

        var application = await _db.Applications
            .AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == request.ApplicationId, cancellationToken)
            .ConfigureAwait(false);

        // An application that does not take requests is as invisible here as in the catalog.
        if (application is null || application.Status != ApplicationStatus.Active || !application.AllowAccessRequests)
        {
            return Result<MyAccessRequestDto>.Failure(
                application is null || application.Status != ApplicationStatus.Active
                    ? AccessErrors.ApplicationNotFound
                    : AccessErrors.RequestsNotAccepted);
        }

        var now = _clock.UtcNow;
        DateTimeOffset? originalEnd = null;
        if (request.Renewal)
        {
            originalEnd = await _db.UserGrants.AsNoTracking()
                .Where(grant => grant.ApplicationId == application.Id && grant.UserId == userId && grant.ExpiresAtUtc > now)
                .Select(grant => grant.ExpiresAtUtc)
                .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            if (originalEnd is null)
            {
                return Result<MyAccessRequestDto>.Failure(AccessErrors.RenewalUnavailable);
            }
        }
        else if (await _access.HasGrantAsync(application.Id, userId, cancellationToken).ConfigureAwait(false))
        {
            return Result<MyAccessRequestDto>.Failure(AccessErrors.AlreadyHasAccess);
        }

        var pending = _db.AccessRequests.Where(candidate => candidate.UserId == userId
            && candidate.ApplicationId == application.Id && candidate.Status == AccessRequestStatus.Pending);

        if (await pending.AnyAsync(cancellationToken).ConfigureAwait(false))
        {
            return Result<MyAccessRequestDto>.Failure(AccessErrors.RequestAlreadyPending);
        }

        var submitted = AccessRequest.Submit(Guid.NewGuid(), application.Id, userId, request.Reason, now, originalEnd);
        if (submitted.IsFailure)
        {
            return Result<MyAccessRequestDto>.Failure(submitted.Error);
        }

        _db.AccessRequests.Add(submitted.Value);
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException)
        {
            _db.Entry(submitted.Value).State = EntityState.Detached;
            if (await pending.AnyAsync(cancellationToken).ConfigureAwait(false))
            {
                return Result<MyAccessRequestDto>.Failure(AccessErrors.RequestAlreadyPending);
            }

            throw;
        }

        var directory = await _directory.FindAsync([userId], cancellationToken).ConfigureAwait(false);
        var requesterName = directory.TryGetValue(userId, out var requester) ? requester.DisplayName : null;

        await _audit.RecordAsync(
                AuditEvent.Succeeded(
                    AccessAuditActions.RequestSubmitted,
                    application.ToAuditSubject(),
                    AccessAudit.Details(
                        ("reason", submitted.Value.Reason),
                        ("renewalOfExpiresAtUtc", originalEnd?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)))),
                cancellationToken)
            .ConfigureAwait(false);

        await _notifier.NotifyAsync(
                new Notice
                {
                    Type = AccessNotificationTypes.RequestSubmitted,
                    Audience = await ReviewAudienceAsync(application, cancellationToken).ConfigureAwait(false),
                    Parameters = new Dictionary<string, string?>
                    {
                        ["user"] = requesterName,
                        ["application"] = application.DisplayName,
                        ["reason"] = submitted.Value.Reason,
                    },
                    Link = "/admin/access-requests",
                },
                cancellationToken)
            .ConfigureAwait(false);

        return Result<MyAccessRequestDto>.Success(submitted.Value.ToMine(application.DisplayName));
    }

    public async Task<Result> CancelAsync(Guid requestId, CancellationToken cancellationToken)
    {
        if (_caller.UserId is not Guid userId)
        {
            return Result.Failure(AccessErrors.SignInRequired);
        }

        // Someone else's request is reported as missing, not as forbidden: its existence is none of the caller's business.
        var request = await _db.AccessRequests
            .SingleOrDefaultAsync(candidate => candidate.Id == requestId && candidate.UserId == userId, cancellationToken)
            .ConfigureAwait(false);

        if (request is null)
        {
            return Result.Failure(AccessErrors.RequestNotFound);
        }

        var cancelled = request.Cancel(_clock.UtcNow);
        if (cancelled.IsFailure)
        {
            return cancelled;
        }

        var saved = await SaveDecisionAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return saved;
        }

        var application = await _db.Applications.AsNoTracking()
            .SingleAsync(candidate => candidate.Id == request.ApplicationId, cancellationToken)
            .ConfigureAwait(false);

        await _audit.RecordAsync(AuditEvent.Succeeded(AccessAuditActions.RequestCancelled, application.ToAuditSubject()), cancellationToken)
            .ConfigureAwait(false);

        return Result.Success();
    }

    // -----------------------------------------------------------------------
    // The reviewers' side.
    // -----------------------------------------------------------------------

    public async Task<Result<AccessRequestPageDto>> ListAsync(AccessRequestQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        var guard = await _authorization.EnsureCanAsync(AccessOperation.ReviewAccessRequests, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<AccessRequestPageDto>.Failure(guard.Error);
        }

        var page = Math.Max(1, query.Page);
        var pageSize = Math.Clamp(query.PageSize, 1, AccessRequestQuery.MaxPageSize);

        var requests = _db.AccessRequests.AsNoTracking();
        if (!_authorization.IsAdministrator)
        {
            var groups = _caller.UserId is Guid userId
                ? await _graph.GroupsOfUserAsync(userId, cancellationToken).ConfigureAwait(false)
                : [];
            var applications = _db.Applications.Where(app => app.AccessRequestApproverGroupId == null
                || groups.Contains(app.AccessRequestApproverGroupId.Value));
            requests = requests.Where(request => applications.Any(app => app.Id == request.ApplicationId));
        }

        var pendingCount = await requests
            .CountAsync(request => request.Status == AccessRequestStatus.Pending, cancellationToken)
            .ConfigureAwait(false);

        if (query.ApplicationId is Guid applicationId)
        {
            requests = requests.Where(request => request.ApplicationId == applicationId);
        }

        if (ParseStatus(query.Status) is { } status)
        {
            requests = requests.Where(request => request.Status == status);
        }

        if (query.Search?.Trim() is { Length: > 0 } search)
        {
            var term = search.ToUpperInvariant();
            var users = await _directory.SearchIdsAsync(search, cancellationToken).ConfigureAwait(false);
            var apps = _db.Applications.Where(app => app.DisplayName.ToUpper().Contains(term) || app.ClientId.ToUpper().Contains(term));
            requests = requests.Where(request => users.Contains(request.UserId)
                || (request.Reason != null && request.Reason.ToUpper().Contains(term))
                || apps.Any(app => app.Id == request.ApplicationId));
        }

        var totalCount = await requests.CountAsync(cancellationToken).ConfigureAwait(false);
        // The waiting ones alone are a queue, the longest-waiting at the top; a mixed list shows them first and
        // everything else newest first.
        var ordered = ParseStatus(query.Status) == AccessRequestStatus.Pending
            ? requests.OrderBy(request => request.CreatedAtUtc)
            : requests
                .OrderBy(request => request.Status == AccessRequestStatus.Pending ? 0 : 1)
                .ThenByDescending(request => request.CreatedAtUtc);

        var items = await ordered
            .ThenBy(request => request.Id)
            .Skip(PageOffset.From(page, pageSize))
            .Take(pageSize)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

        var dtos = await ToDtosAsync(items, cancellationToken).ConfigureAwait(false);

        return Result<AccessRequestPageDto>.Success(new AccessRequestPageDto(dtos, page, pageSize, totalCount, pendingCount));
    }

    public async Task<Result<AccessRequestDto>> ApproveAsync(
        Guid requestId,
        ReviewAccessRequest review,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);

        var loaded = await LoadForReviewAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return Result<AccessRequestDto>.Failure(loaded.Error);
        }

        var (request, application, reviewerId) = loaded.Value;

        if (application.Status != ApplicationStatus.Active)
        {
            return Result<AccessRequestDto>.Failure(AccessErrors.ApplicationNotActive);
        }

        var roles = UserGrantOperations.NormaliseRoles(review.Roles) ?? [];
        var now = _clock.UtcNow;
        UserGrantOperations.StagedGrant? change = null;
        await using (var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            if (request.RenewalOfExpiresAtUtc is { } originalEnd)
            {
                if (originalEnd <= now)
                {
                    return Result<AccessRequestDto>.Failure(AccessErrors.RenewalUnavailable);
                }

                if (review.ExpiresAtUtc is not { } newEnd || newEnd <= originalEnd)
                {
                    return Result<AccessRequestDto>.Failure(AccessErrors.RenewalExpiryInvalid);
                }

                var renewed = await _grants.RenewExpiryAsync(
                        application.Id, request.UserId, request.CreatedAtUtc, originalEnd, newEnd.ToUniversalTime(), cancellationToken)
                    .ConfigureAwait(false);
                if (renewed.IsFailure)
                {
                    return Result<AccessRequestDto>.Failure(renewed.Error);
                }

                roles = renewed.Value;
            }

            var approved = request.Approve(reviewerId, roles, review.Note, now, review.ExpiresAtUtc);
            if (approved.IsFailure)
            {
                return Result<AccessRequestDto>.Failure(approved.Error);
            }

            // The status check prevents races with rejection or withdrawal. The transaction also rolls back
            // any expiry update made by a renewal if the decision cannot be saved.
            var saved = await SaveDecisionAsync(cancellationToken).ConfigureAwait(false);
            if (saved.IsFailure)
            {
                return Result<AccessRequestDto>.Failure(saved.Error);
            }

            if (request.RenewalOfExpiresAtUtc is null)
            {
                var staged = await _grants.StageGrantAsync(
                    application, request.UserId, roles, new ExpiryChange(request.GrantedUntilUtc), cancellationToken).ConfigureAwait(false);
                if (staged.IsFailure)
                {
                    return Result<AccessRequestDto>.Failure(staged.Error);
                }

                change = staged.Value;
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (change is not null)
        {
            await _grants.RecordGrantAsync(application, request.UserId, change, notifyUser: false, cancellationToken).ConfigureAwait(false);
        }

        await RecordDecisionAsync(AccessAuditActions.RequestApproved, AccessNotificationTypes.RequestApproved, request, application, cancellationToken)
            .ConfigureAwait(false);

        return Result<AccessRequestDto>.Success((await ToDtosAsync([request], cancellationToken).ConfigureAwait(false))[0]);
    }

    public async Task<Result<AccessRequestDto>> RejectAsync(
        Guid requestId,
        ReviewAccessRequest review,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(review);

        var loaded = await LoadForReviewAsync(requestId, cancellationToken).ConfigureAwait(false);
        if (loaded.IsFailure)
        {
            return Result<AccessRequestDto>.Failure(loaded.Error);
        }

        var (request, application, reviewerId) = loaded.Value;

        var rejected = request.Reject(reviewerId, review.Note, _clock.UtcNow);
        if (rejected.IsFailure)
        {
            return Result<AccessRequestDto>.Failure(rejected.Error);
        }

        var saved = await SaveDecisionAsync(cancellationToken).ConfigureAwait(false);
        if (saved.IsFailure)
        {
            return Result<AccessRequestDto>.Failure(saved.Error);
        }

        await RecordDecisionAsync(AccessAuditActions.RequestRejected, AccessNotificationTypes.RequestRejected, request, application, cancellationToken)
            .ConfigureAwait(false);

        return Result<AccessRequestDto>.Success((await ToDtosAsync([request], cancellationToken).ConfigureAwait(false))[0]);
    }

    /// <summary>The request to decide, its application and the reviewer, once the reviewer has been allowed.</summary>
    private async Task<Result<(AccessRequest Request, PortalApplication Application, Guid ReviewerId)>> LoadForReviewAsync(
        Guid requestId,
        CancellationToken cancellationToken)
    {
        var guard = await _authorization.EnsureCanAsync(AccessOperation.ReviewAccessRequests, cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<(AccessRequest, PortalApplication, Guid)>.Failure(guard.Error);
        }

        if (_caller.UserId is not Guid reviewerId)
        {
            return Result<(AccessRequest, PortalApplication, Guid)>.Failure(AccessErrors.SignInRequired);
        }

        var request = await _db.AccessRequests
            .SingleOrDefaultAsync(candidate => candidate.Id == requestId, cancellationToken)
            .ConfigureAwait(false);

        if (request is null)
        {
            return Result<(AccessRequest, PortalApplication, Guid)>.Failure(AccessErrors.RequestNotFound);
        }

        var application = await _db.Applications
            .SingleOrDefaultAsync(candidate => candidate.Id == request.ApplicationId, cancellationToken)
            .ConfigureAwait(false);

        if (application is null || (!_authorization.IsAdministrator && application.AccessRequestApproverGroupId is Guid groupId
            && !(await _graph.GroupsOfUserAsync(reviewerId, cancellationToken).ConfigureAwait(false)).Contains(groupId)))
        {
            return Result<(AccessRequest, PortalApplication, Guid)>.Failure(AccessErrors.RequestNotFound);
        }

        if (!request.IsPending)
        {
            return Result<(AccessRequest, PortalApplication, Guid)>.Failure(AccessErrors.RequestNotPending);
        }

        return Result<(AccessRequest, PortalApplication, Guid)>.Success((request, application, reviewerId));
    }

    private async Task<Result> SaveDecisionAsync(CancellationToken cancellationToken)
    {
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(AccessErrors.RequestNotPending);
        }
    }

    private async Task<NoticeAudience> ReviewAudienceAsync(PortalApplication application, CancellationToken cancellationToken)
    {
        if (application.AccessRequestApproverGroupId is not Guid groupId)
        {
            return NoticeAudience.Holders(AccessNotificationRoles.RequestReviewers);
        }

        var members = await _graph.MembersOfGroupAsync(groupId, cancellationToken).ConfigureAwait(false);
        var reviewers = await _authorization.GetRequestReviewersAsync(members, cancellationToken).ConfigureAwait(false);
        return new NoticeAudience(reviewers, []);
    }

    private async Task RecordDecisionAsync(
        string auditAction,
        string notificationType,
        AccessRequest request,
        PortalApplication application,
        CancellationToken cancellationToken)
    {
        await _audit.RecordAsync(
                AuditEvent.Succeeded(
                    auditAction,
                    await _directory.UserSubjectAsync(request.UserId, cancellationToken).ConfigureAwait(false),
                    AccessAudit.Details(
                        ("application", application.DisplayName),
                        ("clientId", application.ClientId),
                        ("roles", request.GrantedRoles.Count > 0 ? AccessAudit.JoinRoles(request.GrantedRoles) : null),
                        ("expiresAtUtc", request.GrantedUntilUtc?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
                        ("renewalOfExpiresAtUtc", request.RenewalOfExpiresAtUtc?.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
                        ("note", request.DecisionNote))),
                cancellationToken)
            .ConfigureAwait(false);

        await _notifier.NotifyAsync(
                new Notice
                {
                    Type = notificationType,
                    Audience = NoticeAudience.Users(request.UserId),
                    Parameters = new Dictionary<string, string?>
                    {
                        ["application"] = application.DisplayName,
                        ["note"] = request.DecisionNote,
                    },
                    Link = "/",
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<AccessRequestDto>> ToDtosAsync(IReadOnlyList<AccessRequest> requests, CancellationToken cancellationToken)
    {
        if (requests.Count == 0)
        {
            return [];
        }

        var applicationIds = requests.Select(request => request.ApplicationId).Distinct().ToArray();
        var applications = await _db.Applications
            .AsNoTracking()
            .Where(application => applicationIds.Contains(application.Id))
            .ToDictionaryAsync(application => application.Id, cancellationToken)
            .ConfigureAwait(false);

        var resolve = await AccessQueries.ResolveUsersAsync(
                _directory,
                requests.Select(request => request.UserId)
                    .Concat(requests.Where(request => request.DecidedByUserId is not null).Select(request => request.DecidedByUserId!.Value)),
                cancellationToken)
            .ConfigureAwait(false);

        var result = new List<AccessRequestDto>(requests.Count);

        foreach (var request in requests)
        {
            var application = applications[request.ApplicationId];

            result.Add(new AccessRequestDto(
                request.Id,
                application.ToReference(),
                resolve(request.UserId),
                request.Reason,
                request.Status.ToContract(),
                request.CreatedAtUtc,
                request.DecidedAtUtc,
                request.DecidedByUserId is Guid reviewer ? resolve(reviewer) : null,
                request.DecisionNote,
                request.GrantedRoles,
                application.RolesToContract(),

                // Only worth the lookups while the decision is still to be made.
                request.IsPending && await _access.HasGrantAsync(application.Id, request.UserId, cancellationToken).ConfigureAwait(false),
                request.GrantedUntilUtc,
                request.RenewalOfExpiresAtUtc));
        }

        return result;
    }

    private static AccessRequestStatus? ParseStatus(string? status) => status?.Trim().ToLowerInvariant() switch
    {
        AccessRequestStatuses.Pending => AccessRequestStatus.Pending,
        AccessRequestStatuses.Approved => AccessRequestStatus.Approved,
        AccessRequestStatuses.Rejected => AccessRequestStatus.Rejected,
        AccessRequestStatuses.Cancelled => AccessRequestStatus.Cancelled,
        _ => null,
    };
}
