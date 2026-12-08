using OpenPortal.Notifications.Application.Abstractions;
using OpenPortal.SharedKernel.Jobs;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Web.Operations;

public sealed class OperationalJobs(IJobRegistry registry, IJobHistory history, IClock clock)
{
    public async Task<IReadOnlyList<SystemJobDto>> ListAsync(CancellationToken cancellationToken)
    {
        var historyByJob = (await history.SummaryAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(run => run.Last.Name, StringComparer.Ordinal);
        var now = clock.UtcNow;
        return registry.Snapshot().Select(job =>
        {
            var stored = historyByJob.GetValueOrDefault(job.Name);
            var last = stored?.Last;
            var useLocal = last is null || job.LastStartedAtUtc > last.StartedAtUtc;
            var startedAt = useLocal ? job.LastStartedAtUtc : last?.StartedAtUtc;
            var overdue = now - (startedAt ?? job.RegisteredAtUtc ?? SystemStatus.StartedAt) > job.Interval * 2;
            return new SystemJobDto(
                job.Name, job.Interval.TotalMinutes, startedAt,
                useLocal ? job.LastDuration?.TotalMilliseconds : last?.DurationMs,
                useLocal ? job.LastSucceeded : last?.Succeeded,
                useLocal ? job.LastResult : last?.Result,
                useLocal ? job.LastError : last?.Error,
                stored?.Runs ?? job.Runs,
                stored?.Failures ?? job.Failures,
                overdue);
        }).ToList();
    }
}
