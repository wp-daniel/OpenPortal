using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore;
using Microsoft.Extensions.Options;
using OpenIddict.Server;
using OpenPortal.Access.Application.Contracts;
using OpenPortal.Access.Domain.Applications;
using OpenPortal.Web.Authentication;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace OpenPortal.Web.Oidc;

/// <summary>Settings for the OpenID Connect server, bound from the <c>Oidc</c> configuration section.</summary>
public sealed class OidcServerOptions
{
    public const string SectionName = "Oidc";

    public Uri? Issuer { get; set; }

    /// <summary>Overrides the default API audience (client id) for registered application clients.</summary>
    public Dictionary<string, string> ApplicationAudiences { get; set; } = new(StringComparer.Ordinal);

    /// <summary>Clients that always require a multifactor authentication context.</summary>
    public string[] RequireMultiFactorFor { get; set; } = [];

    /// <summary>Clients whose back-channel endpoint handles logout scoped to an OIDC session id.</summary>
    public string[] SessionLogoutClients { get; set; } = [];

    /// <summary>
    /// Signs and encrypts tokens with keys that live only in memory. For tests: every restart invalidates
    /// every token that was issued.
    /// </summary>
    public bool UseEphemeralKeys { get; set; }

    /// <summary>PKCS#12 file holding the token signing key. Required outside Development.</summary>
    public string? SigningCertificatePath { get; set; }

    public string? SigningCertificatePassword { get; set; }

    /// <summary>PKCS#12 file holding the token encryption key. Required outside Development.</summary>
    public string? EncryptionCertificatePath { get; set; }

    public string? EncryptionCertificatePassword { get; set; }

    /// <summary>
    /// A folder where the portal keeps its own self-signed signing and encryption certificates, creating them on
    /// first start. For a container: point it at a persistent volume (next to the Data Protection keys) and the
    /// keys survive restarts and are shared by every instance mounting it. Ignored when both certificate paths
    /// are set. Protect the folder like the Data Protection keys: whoever reads it can mint tokens.
    /// </summary>
    public string? CertificatesPath { get; set; }

    /// <summary>Optional password for the certificates kept in <see cref="CertificatesPath"/>.</summary>
    public string? CertificatesPassword { get; set; }

    /// <summary>
    /// Kept short on purpose: an application finds out that access was revoked when it next refreshes,
    /// because the token endpoint re-checks access every time.
    /// </summary>
    public int AccessTokenLifetimeMinutes { get; set; } = 10;

    public int RefreshTokenLifetimeDays { get; set; } = 14;
}

/// <summary>
/// Turns the portal into an OpenID Connect provider for other applications.
/// <para>
/// The endpoints run in pass-through mode: OpenIddict validates the protocol, and
/// <c>ConnectController</c> decides who gets a token, which is where the access check lives. Users sign in
/// only through the authorization-code flow with PKCE and refresh tokens; client credentials give an
/// application a token of its own for the application API, never one for a user.
/// </para>
/// </summary>
public static class OidcServerSetup
{
    public static IServiceCollection AddOpenPortalOidcServer(
        this IServiceCollection services,
        IConfiguration configuration,
        IWebHostEnvironment environment,
        bool requireSecureTransport)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        var section = configuration.GetSection(OidcServerOptions.SectionName);
        var options = section.Get<OidcServerOptions>() ?? new OidcServerOptions();
        services.AddOptions<OidcServerOptions>().Bind(section)
            .Validate(settings => settings.ApplicationAudiences.Values.All(audience => !string.IsNullOrWhiteSpace(audience)
                && audience != ApplicationTokens.Audience && audience != ConnectController.UserInfoAudience),
                "Application audiences must be non-empty and distinct from the portal's own endpoints.")
            .ValidateOnStart();
        services.AddSingleton(provider => provider.GetRequiredService<IOptions<OidcServerOptions>>().Value);

        services.AddOpenIddict()
            .AddServer(server =>
            {
                if (options.Issuer is { } issuer)
                {
                    server.SetIssuer(issuer);
                }

                server.SetAuthorizationEndpointUris("connect/authorize")
                    .SetTokenEndpointUris("connect/token")
                    .SetUserInfoEndpointUris("connect/userinfo")
                    .SetEndSessionEndpointUris("connect/endsession")

                    // An application revokes its refresh token when its user signs out (RFC 7009), and a confidential
                    // one may ask what a token means (RFC 7662). Both are handled by OpenIddict itself.
                    .SetRevocationEndpointUris("connect/revoke")
                    .SetIntrospectionEndpointUris("connect/introspect")

                    // The device flow (RFC 8628): a tool without a browser gets a code there, and the person approves it
                    // on the verification page (the SPA's /device, which posts to connect/verify).
                    .SetDeviceAuthorizationEndpointUris("connect/device")
                    .SetEndUserVerificationEndpointUris("connect/verify");

                // Access tokens are signed JWTs, not encrypted ones: an application's own API validates them with
                // the keys the discovery document publishes (jwks_uri), without calling the portal.
                server.DisableAccessTokenEncryption();

                // Client credentials is the application's own token for the application API; each client may
                // use it only once an administrator gives the application API scopes (OidcClientRegistry).
                server.AllowAuthorizationCodeFlow()
                    .AllowRefreshTokenFlow()
                    .AllowClientCredentialsFlow()
                    .AllowDeviceAuthorizationFlow()
                    .RequireProofKeyForCodeExchange();

                server.RegisterScopes(
                    [
                        Scopes.OpenId,
                        Scopes.Email,
                        Scopes.Profile,
                        Scopes.Phone,
                        Scopes.Address,
                        Scopes.OfflineAccess,
                        PortalScopes.Roles,
                        PortalScopes.Groups,
                        PortalScopes.Organization,
                        .. ApplicationApiScopes.All,
                    ]);

                // Advertised in the discovery document, so a client library knows what to expect.
                server.RegisterClaims(
                [
                    Claims.Subject,
                    Claims.Name,
                    Claims.PreferredUsername,
                    Claims.Email,
                    Claims.Role,
                    ConnectController.GroupsClaim,
                    Claims.AuthenticationMethodReference,
                    Claims.AuthenticationTime,
                    ConnectController.AuthenticationContextClaim,
                    .. StandardClaims.Types,
                ]);

                // Tells applications that the portal posts logout tokens to the back-channel logout URI registered
                // for them (OpenID Connect Back-Channel Logout 1.0).
                server.AddEventHandler<OpenIddictServerEvents.HandleConfigurationRequestContext>(handler =>
                    handler.UseInlineHandler(context =>
                    {
                        context.Metadata["backchannel_logout_supported"] = true;
                        var settings = context.Transaction.GetHttpRequest()?.HttpContext.RequestServices.GetRequiredService<OidcServerOptions>();
                        context.Metadata["backchannel_logout_session_supported"] = settings?.SessionLogoutClients.Length > 0;
                        context.Metadata["acr_values_supported"] = System.Text.Json.JsonSerializer.SerializeToElement(new[] { ConnectController.MultiFactorAcr });

                        return default;
                    }));

                server.SetAccessTokenLifetime(TimeSpan.FromMinutes(options.AccessTokenLifetimeMinutes))
                    .SetRefreshTokenLifetime(TimeSpan.FromDays(options.RefreshTokenLifetimeDays));

                ConfigureKeys(server, options, environment);

                var aspNetCore = server.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableUserInfoEndpointPassthrough()
                    .EnableEndSessionEndpointPassthrough()
                    .EnableEndUserVerificationEndpointPassthrough();

                // Mirrors Identity:Cookie:RequireSecure: the dev server and the tests run over plain http.
                if (!requireSecureTransport)
                {
                    aspNetCore.DisableTransportSecurityRequirement();
                }
            })
            .AddValidation(validation =>
            {
                // Lets the userinfo endpoint authenticate the access tokens this server issued.
                validation.UseLocalServer();
                validation.EnableTokenEntryValidation();
                validation.UseAspNetCore();
            });

        return services;
    }

    private static void ConfigureKeys(
        OpenIddictServerBuilder server,
        OidcServerOptions options,
        IWebHostEnvironment environment)
    {
        if (options.UseEphemeralKeys)
        {
            server.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
            return;
        }

        if (!string.IsNullOrWhiteSpace(options.SigningCertificatePath)
            && !string.IsNullOrWhiteSpace(options.EncryptionCertificatePath))
        {
            server.AddSigningCertificate(LoadCertificate(options.SigningCertificatePath, options.SigningCertificatePassword))
                .AddEncryptionCertificate(LoadCertificate(options.EncryptionCertificatePath, options.EncryptionCertificatePassword));
            return;
        }

        if (!string.IsNullOrWhiteSpace(options.CertificatesPath))
        {
            // Every certificate that has not expired, the successor of one close to its end included: OpenIddict signs
            // (and encrypts) with the valid one that lasts longest and publishes them all.
            var now = DateTimeOffset.UtcNow;
            foreach (var certificate in StoredCertificates.LoadKeyRing(options.CertificatesPath, "signing", X509KeyUsageFlags.DigitalSignature, options.CertificatesPassword, now))
            {
                server.AddSigningCertificate(certificate);
            }

            foreach (var certificate in StoredCertificates.LoadKeyRing(options.CertificatesPath, "encryption", X509KeyUsageFlags.KeyEncipherment, options.CertificatesPassword, now))
            {
                server.AddEncryptionCertificate(certificate);
            }

            return;
        }

        if (environment.IsDevelopment())
        {
            // Self-signed certificates kept in the current user's certificate store, created on first run.
            server.AddDevelopmentEncryptionCertificate().AddDevelopmentSigningCertificate();
            return;
        }

        throw new InvalidOperationException(
            "The OpenID Connect server has no keys. Set Oidc:SigningCertificatePath and "
            + "Oidc:EncryptionCertificatePath (PKCS#12 files, passwords in Oidc:*CertificatePassword), "
            + "or Oidc:CertificatesPath (a persistent folder where the portal creates its own), "
            + "or Oidc:UseEphemeralKeys=true for a throwaway instance.");
    }

    private static X509Certificate2 LoadCertificate(string path, string? password) =>
        X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.EphemeralKeySet);
}
