using OpenPortal.SharedKernel.Jobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Application.Auditing;
using OpenPortal.Access.Application.Notifications;
using OpenPortal.Access.Domain.Applications;
using OpenPortal.Access.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Auditing;
using OpenPortal.SharedKernel.Notifications;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Access.Infrastructure.Services;

/// <summary>
/// Ends temporary access: once a minute, removes the grants and group memberships whose end date has passed, revokes
/// the tokens of whoever lost an application that way, and records each removal (actor: the system, detail
/// <c>reason=expired</c>), which also tells the applications through their webhooks. Until the sweep runs, an expired
/// grant already grants nothing: every access check ignores it.
/// Several instances may run it at once: a row removed by one is simply gone for the others.
/// </summary>
internal sealed partial class AccessExpiryService : BackgroundService
{
    /// <summary>The job's name in the job list (Administration → System).</summary>
    public const string JobName = "access.expiry";

    private readonly IJobRegistry _jobs;

    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(1);

    private static readonly AuditSubject Actor = new(AuditSubjectTypes.System, "access-expiry", null);

    private readonly IServiceScopeFactory _scopes;
    private readonly IClock _clock;
    private readonly ILogger<AccessExpiryService> _logger;

    public AccessExpiryService(IServiceScopeFactory scopes, IClock clock, ILogger<AccessExpiryService> logger, IJobRegistry jobs)
    {
        _jobs = jobs;
        jobs.Register(JobName, Interval, SweepAsync);
        _scopes = scopes;
        _clock = clock;
        _logger = logger;
    }

    /// <summary>Removes what expired now and returns how many grants and memberships went.</summary>
    public async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AccessDbContext>();
        var access = scope.ServiceProvider.GetRequiredService<AccessQueries>();
        var logoutOutbox = scope.ServiceProvider.GetRequiredService<AccessLogoutOutbox>();
        var graph = scope.ServiceProvider.GetRequiredService<GroupGraph>();
        var directory = scope.ServiceProvider.GetRequiredService<IUserDirectory>();
        var audit = scope.ServiceProvider.GetRequiredService<IAuditTrail>();
        var now = _clock.UtcNow;
        var removed = 0;

        await logoutOutbox.ForwardDueAsync(cancellationToken).ConfigureAwait(false);

        await SendPersonalGrantRemindersAsync(db, scope.ServiceProvider.GetRequiredService<INotifier>(), now, cancellationToken)
            .ConfigureAwait(false);

        var userGrants = await db.UserGrants.AsNoTracking().Where(grant => grant.ExpiresAtUtc != null && grant.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var grant in userGrants)
        {
            var application = await db.Applications.SingleOrDefaultAsync(candidate => candidate.Id == grant.ApplicationId, cancellationToken).ConfigureAwait(false);
            var deleted = 0;
            await logoutOutbox.CommitAsync(async () =>
            {
                // An approval or a manual grant can renew the row after the sweep selected it.
                deleted = await db.UserGrants.Where(candidate => candidate.ApplicationId == grant.ApplicationId
                        && candidate.UserId == grant.UserId && candidate.ExpiresAtUtc != null && candidate.ExpiresAtUtc <= now)
                    .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                if (deleted > 0 && application is not null)
                {
                    await access.RevokeIfNoLongerAllowedAsync(application, [grant.UserId], cancellationToken).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
            if (deleted == 0 || application is null)
            {
                continue;
            }

            await audit.RecordAsync(
                    new AuditEvent
                    {
                        Action = AccessAuditActions.UserRevoked,
                        Actor = Actor,
                        Target = await directory.UserSubjectAsync(grant.UserId, cancellationToken).ConfigureAwait(false),
                        Details = AccessAudit.Details(("application", application.DisplayName), ("clientId", application.ClientId), ("reason", "expired")),
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            removed++;
        }

        var groupGrants = await db.GroupGrants.AsNoTracking().Where(grant => grant.ExpiresAtUtc != null && grant.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var grant in groupGrants)
        {
            var application = await db.Applications.SingleOrDefaultAsync(candidate => candidate.Id == grant.ApplicationId, cancellationToken).ConfigureAwait(false);
            var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == grant.GroupId, cancellationToken).ConfigureAwait(false);
            if (application is null || group is null)
            {
                continue;
            }

            var members = await graph.MembersOfGroupAsync(grant.GroupId, cancellationToken).ConfigureAwait(false);

            var deleted = 0;
            await logoutOutbox.CommitAsync(async () =>
            {
                deleted = await db.GroupGrants.Where(candidate => candidate.ApplicationId == grant.ApplicationId
                        && candidate.GroupId == grant.GroupId && candidate.ExpiresAtUtc != null && candidate.ExpiresAtUtc <= now)
                    .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                if (deleted > 0)
                {
                    await access.RevokeIfNoLongerAllowedAsync(application, members, cancellationToken).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
            if (deleted == 0)
            {
                continue;
            }

            await audit.RecordAsync(
                    new AuditEvent
                    {
                        Action = AccessAuditActions.GroupRevoked,
                        Actor = Actor,
                        Target = new AuditSubject(AuditSubjectTypes.Group, group.Id.ToString(), group.Name),
                        Details = AccessAudit.Details(("application", application.DisplayName), ("clientId", application.ClientId), ("reason", "expired")),
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            removed++;
        }

        var memberships = await db.GroupMembers.AsNoTracking().Where(member => member.ExpiresAtUtc != null && member.ExpiresAtUtc <= now)
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var membership in memberships)
        {
            var group = await db.Groups.AsNoTracking().SingleOrDefaultAsync(candidate => candidate.Id == membership.GroupId, cancellationToken).ConfigureAwait(false);
            if (group is null)
            {
                continue;
            }

            var groups = await graph.AncestorsAndSelfAsync([membership.GroupId], cancellationToken).ConfigureAwait(false);
            var applications = await db.GroupGrants
                .Where(grant => groups.Contains(grant.GroupId))
                .Select(grant => grant.ApplicationId)
                .Distinct()
                .Join(db.Applications, id => id, application => application.Id, (_, application) => application)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);

            var deleted = 0;
            await logoutOutbox.CommitAsync(async () =>
            {
                deleted = await db.GroupMembers.Where(candidate => candidate.GroupId == membership.GroupId
                        && candidate.UserId == membership.UserId && candidate.ExpiresAtUtc != null && candidate.ExpiresAtUtc <= now)
                    .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
                if (deleted > 0)
                {
                    foreach (var application in applications)
                    {
                        await access.RevokeIfNoLongerAllowedAsync(application, [membership.UserId], cancellationToken).ConfigureAwait(false);
                    }
                }
            }, cancellationToken).ConfigureAwait(false);
            if (deleted == 0)
            {
                continue;
            }

            await audit.RecordAsync(
                    new AuditEvent
                    {
                        Action = AccessAuditActions.GroupMemberRemoved,
                        Actor = Actor,
                        Target = await directory.UserSubjectAsync(membership.UserId, cancellationToken).ConfigureAwait(false),
                        Details = AccessAudit.Details(("group", group.Name), ("groupId", group.Id.ToString()), ("reason", "expired")),
                    },
                    cancellationToken)
                .ConfigureAwait(false);

            removed++;
        }

        return removed;
    }

    private static async Task SendPersonalGrantRemindersAsync(
        AccessDbContext db, INotifier notifier, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var soon = now.AddDays(7);
        var expiring = await (from grant in db.UserGrants.AsNoTracking()
                              join app in db.Applications on grant.ApplicationId equals app.Id
                              where grant.ExpiryReminderSentAtUtc == null && grant.ExpiresAtUtc > now
                                  && grant.ExpiresAtUtc <= soon && app.Status == ApplicationStatus.Active
                              select new { grant.ApplicationId, grant.UserId, grant.ExpiresAtUtc, app.DisplayName })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        foreach (var grant in expiring)
        {
            var claimed = await db.UserGrants.Where(candidate => candidate.ApplicationId == grant.ApplicationId
                    && candidate.UserId == grant.UserId && candidate.ExpiresAtUtc == grant.ExpiresAtUtc
                    && candidate.ExpiryReminderSentAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ExpiryReminderSentAtUtc, now), cancellationToken)
                .ConfigureAwait(false);
            if (claimed > 0)
            {
                await notifier.NotifyAsync(new Notice
                {
                    Type = AccessNotificationTypes.GrantExpiring,
                    Audience = NoticeAudience.Users(grant.UserId),
                    Parameters = new Dictionary<string, string?>
                    {
                        ["application"] = grant.DisplayName,
                        ["date"] = grant.ExpiresAtUtc?.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture),
                    },
                    Link = "/",
                }, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken).ConfigureAwait(false);

            using var timer = new PeriodicTimer(Interval);

            do
            {
                try
                {
                    var removed = await _jobs.RunAsync(JobName, stoppingToken).ConfigureAwait(false);
                    if (removed > 0)
                    {
                        LogExpired(removed);
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogSweepFailed(exception);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Shutting down.
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Ended {Count} expired grants and memberships.")]
    private partial void LogExpired(int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "The access expiry sweep failed; it will run again shortly.")]
    private partial void LogSweepFailed(Exception exception);
}
