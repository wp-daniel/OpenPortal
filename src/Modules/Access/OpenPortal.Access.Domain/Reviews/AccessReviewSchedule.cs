namespace OpenPortal.Access.Domain.Reviews;

/// <summary>When an application next needs recertification and who should review it.</summary>
public sealed class AccessReviewSchedule(Guid applicationId)
{
    public Guid ApplicationId { get; private set; } = applicationId;

    public Guid OwnerGroupId { get; private set; }

    public int IntervalDays { get; private set; }

    public int DueDays { get; private set; }

    public DateTimeOffset NextRunAtUtc { get; private set; }

    public Guid Revision { get; private set; } = Guid.NewGuid();

    public void Configure(Guid ownerGroupId, int intervalDays, int dueDays, DateTimeOffset nextRunAtUtc)
    {
        OwnerGroupId = ownerGroupId;
        IntervalDays = intervalDays;
        DueDays = dueDays;
        NextRunAtUtc = nextRunAtUtc.ToUniversalTime();
        Revision = Guid.NewGuid();
    }
}
