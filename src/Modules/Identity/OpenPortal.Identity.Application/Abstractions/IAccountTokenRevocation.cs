namespace OpenPortal.Identity.Application.Abstractions;

/// <summary>Ends the user's application authorizations and tokens when their account is suspended.</summary>
public interface IAccountTokenRevocation
{
    Task RevokeAsync(Guid userId, CancellationToken cancellationToken);

    Task RevokeSessionsAsync(Guid userId, IReadOnlyCollection<string> sessionIds, CancellationToken cancellationToken);
}
