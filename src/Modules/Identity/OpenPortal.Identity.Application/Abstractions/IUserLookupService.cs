using OpenPortal.Identity.Application.Contracts;

namespace OpenPortal.Identity.Application.Abstractions;

/// <summary>
/// Read-only lookup of accounts by id, for the host's own use: resolving names for the access screens and
/// identifying the user behind an OpenID Connect sign-in.
/// <para>
/// Unlike <see cref="IUserAdministrationService"/> it performs no caller check, because the sign-in
/// endpoints call it for ordinary users. It therefore exposes only what any signed-in user's own token may
/// carry (id, email, display name) and must not be put behind an endpoint as it is.
/// </para>
/// </summary>
public interface IUserLookupService
{
    Task<UserReferenceDto?> FindAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>
    /// The account's own details that OpenID Connect's standard claims carry (names, language, phone, address), for the
    /// tokens of that same user; null for an unknown id.
    /// </summary>
    Task<UserClaimsProfileDto?> FindClaimsProfileAsync(Guid userId, CancellationToken cancellationToken);

    /// <summary>The account registered with <paramref name="email"/> (compared case-insensitively), if any.</summary>
    Task<UserReferenceDto?> FindByEmailAsync(string email, CancellationToken cancellationToken);

    /// <summary>The ids of every administrator account.</summary>
    Task<IReadOnlyList<Guid>> ListAdministratorIdsAsync(CancellationToken cancellationToken);

    /// <summary>Account ids whose display name or email contains the search term.</summary>
    Task<IReadOnlyList<Guid>> SearchIdsAsync(string search, CancellationToken cancellationToken);

    /// <summary>Returns the accounts that exist among <paramref name="userIds"/>; unknown ids are left out.</summary>
    Task<IReadOnlyList<UserReferenceDto>> FindManyAsync(
        IReadOnlyCollection<Guid> userIds,
        CancellationToken cancellationToken);
}
