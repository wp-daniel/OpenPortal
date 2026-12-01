using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Application.Contracts;

namespace OpenPortal.Web.Authorization;

/// <summary>
/// The pages of the portal that an administrator can grant to groups. This is the single list: the page
/// permission screens, the session and the endpoint checks all read it.
/// <para>
/// To add a page: declare its key here and add it to <see cref="All"/> (with its translation keys), put
/// <see cref="RequirePortalPageAttribute"/> on the endpoints it uses, and give the client route
/// <c>handle.page</c> and the sidebar entry <c>page</c> with the same key. It then appears in the permission
/// matrix by itself. <c>PortalPageCatalogTests</c> fails if an administrative endpoint is not tied to a page or
/// a page has no endpoint.
/// </para>
/// <para>
/// Administrators open every page without a grant. Pages that must stay administrator-only (such as the page
/// permissions themselves) are simply not listed and keep <see cref="Policies.AdministratorOnly"/>.
/// </para>
/// </summary>
public static class PortalPages
{
    public const string Users = "users";
    public const string UsersManage = "users.manage";
    public const string UsersInvite = "users.invite";
    public const string UsersSessions = "users.sessions";
    public const string UsersCredentials = "users.credentials";
    public const string UsersMfa = "users.mfa";
    public const string UsersExport = "users.export";
    public const string UsersDelete = "users.delete";
    public const string UsersAccess = "users.access";
    public const string Groups = "groups";
    public const string Access = "access";
    public const string AccessRequests = "access-requests";
    public const string AccessReviews = "access-reviews";
    public const string Organizations = "organizations";
    public const string Statistics = "statistics";
    public const string Applications = "applications";
    public const string Audit = "audit";
    public const string Announcements = "announcements";
    public const string Legal = "legal";

    /// <summary>Every grantable page, in the order the administration screens list them.</summary>
    public static IReadOnlyList<PortalPageDto> All { get; } =
    [
        new(Users, "nav.users", "nav.identity"),
        new(UsersManage, "users.permissions.manage", "users.permissions.area"),
        new(UsersInvite, "users.permissions.invite", "users.permissions.area"),
        new(UsersSessions, "users.permissions.sessions", "users.permissions.area"),
        new(UsersCredentials, "users.permissions.credentials", "users.permissions.area"),
        new(UsersMfa, "users.permissions.mfa", "users.permissions.area"),
        new(UsersExport, "users.permissions.export", "users.permissions.area"),
        new(UsersDelete, "users.permissions.delete", "users.permissions.area"),
        new(UsersAccess, "users.permissions.access", "users.permissions.area"),
        new(Groups, "nav.groups", "nav.identity"),
        new(Access, "nav.access", "nav.identity"),
        new(AccessRequests, "nav.accessRequests", "nav.identity"),
        new(AccessReviews, "nav.accessReviews", "nav.identity"),
        new(Organizations, "nav.organizations", "nav.identity"),
        new(Applications, "nav.applications", "nav.applications"),
        new(Audit, "nav.audit", "nav.security"),
        new(Statistics, "nav.statistics", "nav.security"),
        new(Legal, "nav.legal", "nav.security"),
        new(Announcements, "nav.announcements", "nav.communication"),
    ];

    private static readonly HashSet<string> UserActions =
        [UsersManage, UsersInvite, UsersSessions, UsersCredentials, UsersMfa, UsersExport, UsersDelete, UsersAccess];

    internal static IReadOnlyList<string> IncludeUserRead(IReadOnlyList<string> pages) =>
        pages.Contains(Users, StringComparer.Ordinal) || !pages.Any(UserActions.Contains) ? pages : [.. pages, Users];
}

/// <summary>Serves <see cref="PortalPages.All"/> to the Access module, which stores grants against the keys.</summary>
internal sealed class PortalPageCatalog : IPortalPageCatalog
{
    private static readonly HashSet<string> Keys = PortalPages.All.Select(page => page.Key).ToHashSet(StringComparer.Ordinal);

    public IReadOnlyList<PortalPageDto> Pages => PortalPages.All;

    public bool IsKnown(string? pageKey) => pageKey is not null && Keys.Contains(pageKey);
}
