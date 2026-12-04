using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using OpenPortal.Access.Infrastructure.Persistence;
using OpenPortal.SharedKernel.Messaging;
using OpenPortal.SharedKernel.Time;

namespace OpenPortal.Access.Infrastructure.Services;

internal sealed class AccessLogoutOutbox(AccessDbContext db, IOutbox delivery, IClock clock, ILogger<AccessLogoutOutbox> logger)
{
    private static readonly TimeSpan LeaseDuration = TimeSpan.FromMinutes(1);
    private readonly List<Guid> _staged = [];

    public async Task CommitAsync(Func<Task> change, CancellationToken cancellationToken)
    {
        await using (var transaction = await db.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false))
        {
            await change().ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        await ForwardStagedAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task StageAsync(IReadOnlyList<OutboxMessageDraft> drafts, CancellationToken cancellationToken)
    {
        if (drafts.Count == 0)
        {
            return;
        }

        var now = clock.UtcNow;
        var pending = drafts.Select(draft => new PendingApplicationLogout
        {
            Id = Guid.NewGuid(), Type = draft.Type, Payload = draft.Payload, Description = draft.Description, AvailableAtUtc = now,
        }).ToArray();
        db.PendingApplicationLogouts.AddRange(pending);
        await db.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        _staged.AddRange(pending.Select(row => row.Id));
    }

    public async Task ForwardStagedAsync(CancellationToken cancellationToken)
    {
        if (_staged.Count == 0)
        {
            return;
        }

        var staged = _staged.ToArray();
        _staged.Clear();
        try
        {
            await ForwardAsync(db.PendingApplicationLogouts.Where(row => staged.Contains(row.Id)), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Forwarding committed application logouts failed. The access sweep will retry them.");
        }
    }

    public Task ForwardDueAsync(CancellationToken cancellationToken) =>
        ForwardAsync(db.PendingApplicationLogouts, cancellationToken);

    private async Task ForwardAsync(IQueryable<PendingApplicationLogout> candidates, CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var pending = await candidates.AsNoTracking().Where(row => row.AvailableAtUtc <= now)
            .OrderBy(row => row.AvailableAtUtc).ThenBy(row => row.Id).Take(100)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        foreach (var row in pending)
        {
            var lease = Guid.NewGuid();
            var due = clock.UtcNow;
            var target = db.PendingApplicationLogouts.Where(candidate => candidate.Id == row.Id);
            var claimed = await target.Where(candidate => candidate.AvailableAtUtc <= due).ExecuteUpdateAsync(setters => setters
                .SetProperty(candidate => candidate.AvailableAtUtc, due + LeaseDuration)
                .SetProperty(candidate => candidate.LeaseId, lease), cancellationToken).ConfigureAwait(false);
            if (claimed == 0)
            {
                continue;
            }

            try
            {
                await delivery.EnqueueAsync(new OutboxMessageDraft(row.Type, row.Payload, row.Description) { MessageId = row.Id },
                    cancellationToken).ConfigureAwait(false);
                await target.Where(candidate => candidate.LeaseId == lease).ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                logger.LogWarning(exception, "The application logout {LogoutId} is still pending and will be retried.", row.Id);
            }
        }
    }
}
