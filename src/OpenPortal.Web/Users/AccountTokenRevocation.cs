using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Identity.Application.Abstractions;
using OpenPortal.Web.Oidc;

namespace OpenPortal.Web.Users;

internal sealed class AccountTokenRevocation(IAccessUserMaintenance access, BackChannelLogoutNotifier logout) : IAccountTokenRevocation
{
    public Task RevokeAsync(Guid userId, CancellationToken cancellationToken) => access.RevokeTokensAsync(userId, cancellationToken);

    public Task RevokeSessionsAsync(Guid userId, IReadOnlyCollection<string> sessionIds, CancellationToken cancellationToken) =>
        logout.CloseSessionsAsync(userId, sessionIds, cancellationToken);
}
