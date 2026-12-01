using Microsoft.EntityFrameworkCore;
using OpenPortal.Notifications.Application.Abstractions;
using OpenPortal.Notifications.Domain;
using OpenPortal.Notifications.Infrastructure.Persistence;

namespace OpenPortal.Notifications.Infrastructure.Services;

internal sealed class JobHistory(NotificationsDbContext db) : IJobHistory
{
    public async Task RecordAsync(JobRunDto run, CancellationToken cancellationToken)
    {
        db.JobRuns.Add(new JobRun(run.Name, run.Instance, run.StartedAtUtc, run.DurationMs, run.Succeeded, run.Result, run.Error));
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<JobHistorySummary>> SummaryAsync(CancellationToken cancellationToken)
    {
        var counts = await db.JobRuns.AsNoTracking().GroupBy(run => run.Name)
            .Select(group => new { Name = group.Key, Runs = group.Count(), Failures = group.Count(run => !run.Succeeded) })
            .ToDictionaryAsync(group => group.Name, cancellationToken).ConfigureAwait(false);
        var last = await db.JobRuns.AsNoTracking().GroupBy(run => run.Name)
            .Select(group => group.OrderByDescending(run => run.StartedAtUtc).ThenByDescending(run => run.Id).First())
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return last.Select(run =>
        {
            var count = counts.GetValueOrDefault(run.Name);
            return new JobHistorySummary(ToDto(run), count?.Runs ?? 1, count?.Failures ?? (run.Succeeded ? 0 : 1));
        }).ToList();
    }

    public async Task<IReadOnlyList<JobRunDto>> RecentAsync(CancellationToken cancellationToken) =>
        (await db.JobRuns.AsNoTracking().OrderByDescending(run => run.StartedAtUtc).ThenByDescending(run => run.Id)
            .Take(50).ToListAsync(cancellationToken).ConfigureAwait(false)).Select(ToDto).ToList();

    private static JobRunDto ToDto(JobRun run) =>
        new(run.Name, run.Instance, run.StartedAtUtc, run.DurationMs, run.Succeeded, run.Result, run.Error);
}
