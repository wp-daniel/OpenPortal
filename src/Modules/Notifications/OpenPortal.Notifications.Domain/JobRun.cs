namespace OpenPortal.Notifications.Domain;

public sealed class JobRun(string name, string instance, DateTimeOffset startedAtUtc, long durationMs, bool succeeded, int? result, string? error)
{
    public Guid Id { get; private set; } = Guid.NewGuid();

    public string Name { get; private set; } = name;

    public string Instance { get; private set; } = instance;

    public DateTimeOffset StartedAtUtc { get; private set; } = startedAtUtc;

    public long DurationMs { get; private set; } = durationMs;

    public bool Succeeded { get; private set; } = succeeded;

    public int? Result { get; private set; } = result;

    public string? Error { get; private set; } = error;
}
