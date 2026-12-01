using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenPortal.Access.Application.Auditing;
using OpenPortal.Access.Application.Contracts;
using OpenPortal.Access.Application.Notifications;
using OpenPortal.Access.Domain;
using OpenPortal.Access.Domain.Applications;
using OpenPortal.Access.Domain.Reviews;
using OpenPortal.SharedKernel.Auditing;
using OpenPortal.SharedKernel.Jobs;
using OpenPortal.SharedKernel.Notifications;
using OpenPortal.SharedKernel.Results;

namespace OpenPortal.Access.Infrastructure.Services;

internal sealed partial class AccessReviewService
{
    private static readonly AuditSubject ReviewScheduler = new(AuditSubjectTypes.System, "access-reviews", null);

    public async Task<Result<IReadOnlyList<AccessReviewScheduleDto>>> ListSchedulesAsync(CancellationToken cancellationToken)
    {
        var guard = await GuardAsync(cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<IReadOnlyList<AccessReviewScheduleDto>>.Failure(guard.Error);
        }

        var schedules = await (from schedule in _db.AccessReviewSchedules.AsNoTracking()
                               join application in _db.Applications on schedule.ApplicationId equals application.Id
                               join owner in _db.Groups on schedule.OwnerGroupId equals owner.Id
                               orderby application.DisplayName
                               select new AccessReviewScheduleDto(
                                   application.Id, application.DisplayName, new GroupReferenceDto(owner.Id, owner.Name),
                                   schedule.IntervalDays, schedule.DueDays, schedule.NextRunAtUtc))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return Result<IReadOnlyList<AccessReviewScheduleDto>>.Success(schedules);
    }

    public async Task<Result<AccessReviewScheduleDto>> SaveScheduleAsync(
        Guid applicationId, SaveAccessReviewScheduleRequest request, CancellationToken cancellationToken)
    {
        var guard = await GuardAsync(cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return Result<AccessReviewScheduleDto>.Failure(guard.Error);
        }

        if (request.IntervalDays is < 1 or > 365 || request.DueDays is < 1 or > 365)
        {
            return Result<AccessReviewScheduleDto>.Failure(AccessReviewErrors.ScheduleDaysInvalid);
        }

        var application = await _db.Applications.AsNoTracking()
            .SingleOrDefaultAsync(candidate => candidate.Id == applicationId, cancellationToken).ConfigureAwait(false);
        if (application is null)
        {
            return Result<AccessReviewScheduleDto>.Failure(AccessErrors.ApplicationNotFound);
        }

        var owner = await _db.Groups.AsNoTracking().Where(group => group.Id == request.OwnerGroupId)
            .Select(group => new GroupReferenceDto(group.Id, group.Name)).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (owner is null)
        {
            return Result<AccessReviewScheduleDto>.Failure(AccessErrors.GroupNotFound);
        }

        var schedule = await _db.AccessReviewSchedules.FindAsync([applicationId], cancellationToken).ConfigureAwait(false);
        var next = request.NextRunAtUtc ?? schedule?.NextRunAtUtc ?? _clock.UtcNow;
        if (schedule is null)
        {
            schedule = new AccessReviewSchedule(applicationId);
            _db.AccessReviewSchedules.Add(schedule);
        }

        schedule.Configure(owner.Id, request.IntervalDays, request.DueDays, next);
        try
        {
            await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result<AccessReviewScheduleDto>.Failure(AccessReviewErrors.ConcurrentChange);
        }

        await RecordScheduleAsync(applicationId, application.DisplayName, "saved", cancellationToken).ConfigureAwait(false);
        return Result<AccessReviewScheduleDto>.Success(new AccessReviewScheduleDto(
            applicationId, application.DisplayName, owner, schedule.IntervalDays, schedule.DueDays, schedule.NextRunAtUtc));
    }

    public async Task<Result> DeleteScheduleAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var guard = await GuardAsync(cancellationToken).ConfigureAwait(false);
        if (guard.IsFailure)
        {
            return guard;
        }

        var removed = await _db.AccessReviewSchedules.Where(schedule => schedule.ApplicationId == applicationId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        if (removed > 0)
        {
            await RecordScheduleAsync(applicationId, null, "removed", cancellationToken).ConfigureAwait(false);
        }

        return Result.Success();
    }

    internal async Task<int> RunScheduledAsync(CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        var schedules = await _db.AccessReviewSchedules.AsNoTracking().Where(schedule => schedule.NextRunAtUtc <= now)
            .OrderBy(schedule => schedule.NextRunAtUtc).ToListAsync(cancellationToken).ConfigureAwait(false);

        var count = 0;
        foreach (var schedule in schedules)
        {
            var application = await _db.Applications.AsNoTracking().SingleOrDefaultAsync(
                app => app.Id == schedule.ApplicationId && app.Status == ApplicationStatus.Active, cancellationToken).ConfigureAwait(false);
            if (application is null)
            {
                continue;
            }

            var review = await StartScheduledAsync(schedule, application, now, cancellationToken).ConfigureAwait(false);
            if (review is not null)
            {
                await RecordStartedAsync(application, review, ReviewScheduler, schedule.OwnerGroupId, cancellationToken).ConfigureAwait(false);
                count++;
            }
        }

        return count + await SendReviewRemindersAsync(now, cancellationToken).ConfigureAwait(false);
    }

    private async Task<AccessReview?> StartScheduledAsync(
        AccessReviewSchedule schedule, PortalApplication application, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var transaction = await _db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        var scheduleRow = _db.AccessReviewSchedules.Where(candidate => candidate.ApplicationId == schedule.ApplicationId
            && candidate.Revision == schedule.Revision);

        // Claim and advance the schedule in the same transaction as the review.
        var nextRun = now.AddDays(schedule.IntervalDays);
        var revision = Guid.NewGuid();
        if (await scheduleRow.ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.NextRunAtUtc, nextRun)
                .SetProperty(candidate => candidate.Revision, revision), cancellationToken).ConfigureAwait(false) == 0)
        {
            return null;
        }

        AccessReview? review = null;
        var hasOpenReview = await _db.AccessReviews.AnyAsync(candidate => candidate.ApplicationId == application.Id
            && candidate.Status == AccessReviewStatus.Open, cancellationToken).ConfigureAwait(false);
        if (!hasOpenReview)
        {
            var request = new StartAccessReviewRequest(application.Id, null, now.AddDays(schedule.DueDays));
            var built = await BuildReviewAsync(application, request, createdById: null, cancellationToken).ConfigureAwait(false);
            if (built.IsSuccess)
            {
                review = built.Value;
                _db.AccessReviews.Add(review);
                await _db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return review;
    }

    private async Task<int> SendReviewRemindersAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var until = now.AddDays(2);
        var reviews = await (from review in _db.AccessReviews.AsNoTracking()
                             join app in _db.Applications on review.ApplicationId equals app.Id
                             where review.Status == AccessReviewStatus.Open && review.ReminderSentAtUtc == null && review.DueAtUtc <= until
                             select new { review.Id, review.ApplicationId, review.Name, review.DueAtUtc, app.DisplayName })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        var count = 0;
        foreach (var review in reviews)
        {
            var claimed = await _db.AccessReviews.Where(candidate => candidate.Id == review.Id
                    && candidate.Status == AccessReviewStatus.Open && candidate.ReminderSentAtUtc == null)
                .ExecuteUpdateAsync(setters => setters.SetProperty(candidate => candidate.ReminderSentAtUtc, now), cancellationToken)
                .ConfigureAwait(false);
            if (claimed == 0)
            {
                continue;
            }

            var owner = await _db.AccessReviewSchedules.Where(schedule => schedule.ApplicationId == review.ApplicationId)
                .Select(schedule => (Guid?)schedule.OwnerGroupId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
            await _notifier.NotifyAsync(
                new Notice
                {
                    Type = AccessNotificationTypes.ReviewDue,
                    Audience = await ReviewAudienceAsync(owner, cancellationToken).ConfigureAwait(false),
                    Parameters = new Dictionary<string, string?>
                    {
                        ["review"] = review.Name,
                        ["application"] = review.DisplayName,
                        ["date"] = review.DueAtUtc?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    },
                    Link = $"/admin/access-reviews/{review.Id}",
                },
                cancellationToken).ConfigureAwait(false);
            count++;
        }

        return count;
    }

    private async Task<NoticeAudience> ReviewAudienceAsync(Guid? groupId, CancellationToken cancellationToken)
    {
        if (groupId is not { } owner)
        {
            return NoticeAudience.Holders(AccessNotificationRoles.AccessReviewers);
        }

        var members = await _graph.MembersOfGroupAsync(owner, cancellationToken).ConfigureAwait(false);
        var reviewers = await _authorization.GetAccessReviewersAsync(members, cancellationToken).ConfigureAwait(false);
        return new NoticeAudience(reviewers, []);
    }

    private Task RecordScheduleAsync(Guid applicationId, string? name, string action, CancellationToken cancellationToken) =>
        _audit.RecordAsync(
            AuditEvent.Succeeded(AccessAuditActions.ReviewScheduleChanged,
                new AuditSubject(AuditSubjectTypes.Application, applicationId.ToString(), name),
                AccessAudit.Details(("change", action))),
            cancellationToken);
}

internal sealed class AccessReviewSweep : BackgroundService
{
    private static readonly TimeSpan Interval = TimeSpan.FromMinutes(15);
    private readonly IServiceScopeFactory _scopes;
    private readonly IJobRegistry _jobs;
    private readonly ILogger<AccessReviewSweep> _logger;
    private const string JobName = "access.reviews";

    public AccessReviewSweep(IServiceScopeFactory scopes, IJobRegistry jobs, ILogger<AccessReviewSweep> logger)
    {
        _scopes = scopes;
        _jobs = jobs;
        _logger = logger;
        jobs.Register(JobName, Interval, SweepAsync);
    }

    private async Task<int> SweepAsync(CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<AccessReviewService>()
            .RunScheduledAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromMinutes(1), stoppingToken).ConfigureAwait(false);
        using var timer = new PeriodicTimer(Interval);
        do
        {
            try
            {
                await _jobs.RunAsync(JobName, stoppingToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                _logger.LogWarning(exception, "The access review schedule sweep failed");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
