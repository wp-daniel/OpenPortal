using OpenPortal.SharedKernel.Messaging;

namespace OpenPortal.Access.Application.Abstractions;

/// <summary>Captures logout notices from the affected OIDC authorizations before they are revoked.</summary>
public interface IApplicationSessionLogout
{
    Task<IReadOnlyList<OutboxMessageDraft>> PrepareAsync(string? subject, string? clientKey, CancellationToken cancellationToken);
}
