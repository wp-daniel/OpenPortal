namespace OpenPortal.Access.Application.Abstractions;

/// <summary>Queues logout for the affected user sessions before their OIDC authorizations are revoked.</summary>
public interface IApplicationSessionLogout
{
    Task NotifyAsync(string? subject, string? clientKey, CancellationToken cancellationToken);
}
