using Microsoft.EntityFrameworkCore;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Infrastructure.Persistence;

namespace OpenPortal.Access.Infrastructure.Services;

/// <summary>Erases an account's access data and ends its application sessions. See <see cref="IAccessUserMaintenance"/>.</summary>
internal sealed class AccessUserMaintenance : IAccessUserMaintenance
{
    private readonly AccessDbContext _db;
    private readonly OidcClientRegistry _clients;
    private readonly AccessLogoutOutbox _outbox;

    public AccessUserMaintenance(AccessDbContext db, OidcClientRegistry clients, AccessLogoutOutbox outbox)
    {
        _db = db;
        _clients = clients;
        _outbox = outbox;
    }

    public Task ForgetUserAsync(Guid userId, CancellationToken cancellationToken) => _outbox.CommitAsync(async () =>
    {
        await _db.UserGrants
            .Where(grant => grant.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        await _db.GroupMembers
            .Where(member => member.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        await _db.AccessRequests
            .Where(request => request.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        await _db.OrganizationMembers
            .Where(member => member.UserId == userId)
            .ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);

        // Nothing grants the account anything any more; its tokens go in every application at once.
        await RevokeTokensAsync(userId, cancellationToken).ConfigureAwait(false);
    }, cancellationToken);

    public Task RevokeTokensAsync(Guid userId, CancellationToken cancellationToken) =>
        _clients.RevokeUserAsync(userId, cancellationToken);
}
