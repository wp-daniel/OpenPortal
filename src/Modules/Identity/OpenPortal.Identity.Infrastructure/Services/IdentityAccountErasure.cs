using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using OpenPortal.Identity.Application.Abstractions;
using OpenPortal.Identity.Application.Auditing;
using OpenPortal.Identity.Domain.Users;
using OpenPortal.Identity.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Auditing;
using OpenPortal.SharedKernel.Results;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Identity.Infrastructure.Services;

/// <summary>Deletes an account and records it. See <see cref="IAccountErasure"/>.</summary>
internal sealed class IdentityAccountErasure : IAccountErasure
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly UserLookup _userLookup;
    private readonly IAuditTrail _audit;
    private readonly IdentityDbContext _db;
    private readonly IClock _clock;

    public IdentityAccountErasure(UserManager<ApplicationUser> userManager, UserLookup userLookup, IAuditTrail audit, IdentityDbContext db, IClock clock)
    {
        _userManager = userManager;
        _userLookup = userLookup;
        _audit = audit;
        _db = db;
        _clock = clock;
    }

    public async Task<Result> EraseScheduledAsync(Guid userId, AuditSubject actor, CancellationToken cancellationToken)
    {
        var lookup = await _userLookup.FindAsync(userId, cancellationToken).ConfigureAwait(false);

        if (lookup.IsFailure)
        {
            return Result.Failure(lookup.Error);
        }

        return lookup.Value.DeletionScheduledAtUtc is { } due && due <= _clock.UtcNow
            ? await EraseAsync(lookup.Value, actor, cancellationToken).ConfigureAwait(false)
            : Result.Failure(UserErrors.DeletionNotScheduled);
    }

    public async Task<IReadOnlyList<Guid>> DueForDeletionAsync(DateTimeOffset now, CancellationToken cancellationToken) =>
        await _userManager.Users
            .Where(user => user.DeletionScheduledAtUtc != null && user.DeletionScheduledAtUtc <= now)
            .Select(user => user.Id)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);

    public async Task<IReadOnlyList<Guid>> PendingCleanupAsync(CancellationToken cancellationToken) =>
        await _db.AccountErasureCleanups.OrderBy(item => item.CreatedAtUtc)
            .Select(item => item.UserId).ToListAsync(cancellationToken).ConfigureAwait(false);

    public async Task CompleteCleanupAsync(Guid userId, CancellationToken cancellationToken) =>
        await _db.AccountErasureCleanups.Where(item => item.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

    /// <summary>Deletes an account already loaded (and, for an administrator's request, already checked).</summary>
    public async Task<Result> EraseAsync(ApplicationUser user, AuditSubject? actor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(user);

        // Named before it goes: the entry keeps the email the account had.
        var subject = user.ToAuditSubject();

        // Roles, claims, logins, the picture, legal acceptances and tokens go with the account (cascading keys in
        // the Identity schema). UserStore saves the user delete and the cleanup row in the same context.
        var cleanup = _db.AccountErasureCleanups.Add(new AccountErasureCleanup(user.Id, _clock.UtcNow));
        IdentityResult deleted;
        try
        {
            deleted = await _userManager.DeleteAsync(user).ConfigureAwait(false);
        }
        finally
        {
            // A bulk caller can continue in this scope after a failed delete.
            if (cleanup.State == EntityState.Added)
            {
                cleanup.State = EntityState.Detached;
                _db.Entry(user).State = EntityState.Detached;
            }
        }

        if (!deleted.Succeeded)
        {
            return Result.Failure(deleted.ToError(UserErrors.DeleteFailed));
        }

        await _audit.RecordAsync(
                AuditEvent.Succeeded(IdentityAuditActions.UserDeleted, subject) with { Actor = actor },
                cancellationToken)
            .ConfigureAwait(false);

        return Result.Success();
    }
}
