namespace OpenPortal.Client;

/// <summary>
/// How an application connects to its OpenPortal instance. Bound from the <c>OpenPortal</c> configuration
/// section. Keep <see cref="ClientSecret"/> and <see cref="ProvisioningKey"/> in user secrets or the
/// environment, never in a committed settings file.
/// </summary>
public sealed class OpenPortalClientOptions
{
    public const string SectionName = "OpenPortal";

    /// <summary>The portal's address as the browser reaches it, for example <c>https://portal.example.com</c>.</summary>
    public string Authority { get; set; } = string.Empty;

    /// <summary>The client id registered in the portal (lower-case letters, digits, hyphens, underscores).</summary>
    public string ClientId { get; set; } = string.Empty;

    /// <summary>The API audience configured at the provider. Defaults to <see cref="ClientId"/>.</summary>
    public string? ApiAudience { get; set; }

    /// <summary>Temporary compatibility with access tokens issued before the provider assigned API audiences.</summary>
    public bool AllowLegacyAccessTokensWithoutAudience { get; set; }

    /// <summary>Verify JWT revocation at the authority on each API request. Requires a confidential client.</summary>
    public bool ValidateApiTokensOnline { get; set; }

    /// <summary>Require the application to register a shared cache for back-channel logout.</summary>
    public bool RequireSharedLogoutCache { get; set; }

    /// <summary>
    /// Issued by the portal when an administrator approves or registers the application. Until it is set the
    /// application announces itself but cannot sign anyone in.
    /// </summary>
    public string? ClientSecret { get; set; }

    /// <summary>The portal's shared provisioning key. When blank, the application does not announce itself.</summary>
    public string? ProvisioningKey { get; set; }

    /// <summary>Name shown to administrators and on users' launchpads. Defaults to the client id.</summary>
    public string? DisplayName { get; set; }

    public string? Description { get; set; }

    /// <summary>
    /// This application's public address, for example <c>https://crm.example.com</c>. The announced
    /// redirect URIs are built from it, so it is required for announcing.
    /// </summary>
    public string? BaseUrl { get; set; }

    /// <summary>Reported to the portal; defaults to the entry assembly's informational version.</summary>
    public string? Version { get; set; }

    public string CallbackPath { get; set; } = "/signin-oidc";

    public string SignedOutCallbackPath { get; set; } = "/signout-callback-oidc";

    /// <summary>
    /// Where the portal posts a logout token when the user signs out of it (OpenID Connect Back-Channel Logout).
    /// Announced to the portal; map it with <c>MapOpenPortalBackChannelLogout()</c>. Empty turns single logout off.
    /// </summary>
    public string? BackChannelLogoutPath { get; set; } = "/signout-backchannel";

    /// <summary>Revoke the refresh token at the portal when the user signs out here (RFC 7009).</summary>
    public bool RevokeTokensOnSignOut { get; set; } = true;

    /// <summary>How often the application re-announces itself, which the portal shows as "last seen".</summary>
    public int AnnounceIntervalMinutes { get; set; } = 5;

    /// <summary>Set to false only for a portal running on plain http during development.</summary>
    public bool RequireHttpsMetadata { get; set; } = true;

    /// <summary>
    /// The roles this application checks (<c>User.IsInRole("sales")</c>). They are announced to the portal,
    /// where administrators assign them to groups and users; the signed-in user's roles come back as
    /// <c>role</c> claims. A role already in the portal is never renamed or removed by an announcement.
    /// </summary>
    public IList<OpenPortalRole> Roles { get; } = [];

    /// <summary>
    /// Asks for the <c>roles</c> scope, so the user's roles in this application arrive as <c>role</c> claims.
    /// Turn off only against a portal older than the roles feature, which does not know the scope.
    /// </summary>
    public bool RequestRoles { get; set; } = true;

    /// <summary>
    /// Asks for the <c>groups</c> scope. Whether any group names arrive is the portal administrator's choice
    /// (the application's "groups in tokens" setting); the scope only lets them.
    /// </summary>
    public bool RequestGroups { get; set; } = true;

    /// <summary>
    /// Asks for the <c>organization</c> scope, so an application set to work per organization in the portal learns
    /// which one the user signed in for (read it with <see cref="OpenPortalClaims.GetOpenPortalOrganization"/>). To
    /// sign in for a given organization, add <c>organization=&lt;slug&gt;</c> to the challenge's parameters.
    /// </summary>
    public bool RequestOrganization { get; set; } = true;

    /// <summary>Asks for the <c>phone</c> scope: <c>phone_number</c> and <c>phone_number_verified</c>, when the user has a number.</summary>
    public bool RequestPhone { get; set; }

    /// <summary>Asks for the <c>address</c> scope: the user's postal <c>address</c> (a JSON object), when they have one.</summary>
    public bool RequestAddress { get; set; }

    /// <summary>
    /// Sends <c>max_age</c>: a user whose last sign-in to the portal is older than this many minutes proves who they are
    /// again before coming back (0 asks every time). The identity token's <c>auth_time</c> says when they did. Null
    /// (the default) accepts any portal session.
    /// </summary>
    public int? MaxAgeMinutes { get; set; }
}

/// <summary>A role the application checks, as it is announced to the portal.</summary>
public sealed class OpenPortalRole
{
    /// <summary>What the application checks: lower-case letters, digits, <c>- _ . :</c>.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>The name administrators see when they assign it. Defaults to the key.</summary>
    public string? DisplayName { get; set; }

    public string? Description { get; set; }
}
