namespace OpenPortal.Notifications.Application.Abstractions;

public sealed record JobRunDto(string Name, string Instance, DateTimeOffset StartedAtUtc, long DurationMs, bool Succeeded, int? Result, string? Error);

public sealed record JobHistorySummary(JobRunDto Last, int Runs, int Failures);

/// <summary>Operational job results shared by the instances of the portal.</summary>
public interface IJobHistory
{
    Task RecordAsync(JobRunDto run, CancellationToken cancellationToken);

    Task<IReadOnlyList<JobHistorySummary>> SummaryAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<JobRunDto>> RecentAsync(CancellationToken cancellationToken);
}
