namespace OpenPortal.Identity.Domain.Users;

/// <summary>Tracks the cleanup owed by other modules after Identity deletes an account.</summary>
public sealed class AccountErasureCleanup(Guid userId, DateTimeOffset createdAtUtc)
{
    public Guid UserId { get; private set; } = userId;

    public DateTimeOffset CreatedAtUtc { get; private set; } = createdAtUtc;
}
