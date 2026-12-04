using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace OpenPortal.Client;

/// <summary>Optional shared registry with an atomic maximum update for concurrent logout deliveries.</summary>
public interface IOpenPortalLogoutStore
{
    Task<long?> GetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Keeps the greater of the stored timestamp and <paramref name="revokedAtUnixMilliseconds"/>.</summary>
    Task SetLatestAsync(string key, long revokedAtUnixMilliseconds, TimeSpan retention, CancellationToken cancellationToken);
}

/// <summary>
/// Remembers when the portal said a user signed out (back-channel logout), so this application's cookie sessions
/// started before that moment end at their next request. Kept in <see cref="IDistributedCache"/>: in memory for one
/// instance, or a shared cache (Redis) when the application runs on several.
/// </summary>
public sealed class OpenPortalLogoutRegistry
{
    private static readonly TimeSpan Remembered = TimeSpan.FromDays(30);

    private readonly IDistributedCache _cache;
    private readonly IOpenPortalLogoutStore? _store;
    private readonly SemaphoreSlim _update = new(1, 1);

    public OpenPortalLogoutRegistry(IDistributedCache cache) : this(cache, null)
    {
    }

    public OpenPortalLogoutRegistry(IDistributedCache cache, IOpenPortalLogoutStore? store)
    {
        _cache = cache;
        _store = store;
    }

    public Task MarkSignedOutAsync(string subject, DateTimeOffset at, CancellationToken cancellationToken) =>
        _cache.SetStringAsync(
            Key(subject),
            at.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Remembered },
            cancellationToken);

    public async Task<DateTimeOffset?> SignedOutAtAsync(string subject, CancellationToken cancellationToken) =>
        await _cache.GetStringAsync(Key(subject), cancellationToken).ConfigureAwait(false) is { } value
        && long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var seconds)
            ? DateTimeOffset.FromUnixTimeSeconds(seconds)
            : null;

    private static string Key(string subject) => "openportal:signed-out:" + subject;

    internal async Task MarkSignedOutAsync(string authority, string clientId, string subject, long revokedAt, CancellationToken cancellationToken)
    {
        var key = Key(authority, clientId, subject);
        if (_store is not null)
        {
            await _store.SetLatestAsync(key, revokedAt, Remembered, cancellationToken).ConfigureAwait(false);
            return;
        }

        await _update.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var saved = await ReadTimestampAsync(key, cancellationToken).ConfigureAwait(false);
            if (saved is null || saved < revokedAt)
            {
                await _cache.SetStringAsync(key, revokedAt.ToString(CultureInfo.InvariantCulture),
                    new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = Remembered }, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _update.Release();
        }
    }

    internal Task<long?> SignedOutAtAsync(string authority, string clientId, string subject, CancellationToken cancellationToken) =>
        _store?.GetAsync(Key(authority, clientId, subject), cancellationToken)
        ?? ReadTimestampAsync(Key(authority, clientId, subject), cancellationToken);

    private async Task<long?> ReadTimestampAsync(string key, CancellationToken cancellationToken) =>
        long.TryParse(await _cache.GetStringAsync(key, cancellationToken).ConfigureAwait(false),
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp) ? timestamp : null;

    private static string Key(string authority, string clientId, string subject) =>
        "openportal:application-logout:" + JsonSerializer.Serialize(new[] { authority.TrimEnd('/'), clientId, subject });
}

/// <summary>Single logout and token hygiene for applications that sign in through OpenPortal.</summary>
public static partial class OpenPortalSingleLogout
{
    private const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";
    private const string SessionStarted = "openportal.session_started";

    internal static Task RecordSessionStartAsync(CookieSigningInContext context)
    {
        context.Properties.Items.TryAdd(SessionStarted, DateTimeOffset.UtcNow.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Ends a cookie session the portal said is over: the user signed out of the portal after this session began.
    /// </summary>
    internal static async Task ValidatePrincipalAsync(CookieValidatePrincipalContext context)
    {
        var subject = context.Principal?.FindFirst("sub")?.Value;
        if (subject is null || context.Properties.IssuedUtc is not { } issued)
        {
            return;
        }

        var registry = context.HttpContext.RequestServices.GetRequiredService<OpenPortalLogoutRegistry>();
        var options = context.HttpContext.RequestServices.GetRequiredService<IOptions<OpenPortalClientOptions>>().Value;
        var hasStart = long.TryParse(context.Properties.GetString(SessionStarted), NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp);
        var started = hasStart ? timestamp : issued.ToUnixTimeMilliseconds();
        var cancellationToken = context.HttpContext.RequestAborted;
        if (await registry.SignedOutAtAsync(options.Authority, options.ClientId, "sub:" + subject, cancellationToken).ConfigureAwait(false) >= started
            || (context.Principal?.FindFirst("sid")?.Value is { Length: > 0 } sid
                && await registry.SignedOutAtAsync(options.Authority, options.ClientId, "sid:" + sid, cancellationToken).ConfigureAwait(false) >= started)
            || (!hasStart && await registry.SignedOutAtAsync(subject, cancellationToken).ConfigureAwait(false) >= issued.AddSeconds(-1)))
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme).ConfigureAwait(false);
        }
    }

    /// <summary>Revokes the refresh token at the portal before signing out there, so it cannot be redeemed later.</summary>
    internal static async Task RevokeRefreshTokenAsync(RedirectContext context)
    {
        // The tokens live in the cookie session that is ending (SaveTokens).
        var session = await context.HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme).ConfigureAwait(false);
        var refreshToken = session.Properties?.GetTokenValue("refresh_token");
        if (refreshToken is null || context.Options.ConfigurationManager is not { } manager)
        {
            return;
        }

        try
        {
            var configuration = await manager.GetConfigurationAsync(context.HttpContext.RequestAborted).ConfigureAwait(false);
            if (string.IsNullOrEmpty(configuration.RevocationEndpoint))
            {
                return;
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, configuration.RevocationEndpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["token"] = refreshToken,
                    ["token_type_hint"] = "refresh_token",
                    ["client_id"] = context.Options.ClientId!,
                    ["client_secret"] = context.Options.ClientSecret ?? string.Empty,
                }),
            };

            using var response = await context.Options.Backchannel.SendAsync(request, context.HttpContext.RequestAborted).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or InvalidOperationException
            || exception is OperationCanceledException && !context.HttpContext.RequestAborted.IsCancellationRequested)
        {
            // Best effort: the portal revokes the tokens itself when access ends, and they expire anyway.
            LogRevocationFailed(context.HttpContext.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(OpenPortalSingleLogout)), exception);
        }
    }

    /// <summary>
    /// Maps the endpoint the portal posts logout tokens to (OpenID Connect Back-Channel Logout 1.0). A valid token
    /// ends every session of its user in this application at the next request. Map it at
    /// <see cref="OpenPortalClientOptions.BackChannelLogoutPath"/> (the default), which is what the application
    /// announces to the portal.
    /// </summary>
    public static IEndpointConventionBuilder MapOpenPortalBackChannelLogout(this IEndpointRouteBuilder endpoints, string? pattern = null)
    {
        ArgumentNullException.ThrowIfNull(endpoints);

        var path = pattern
            ?? endpoints.ServiceProvider.GetRequiredService<IOptions<OpenPortalClientOptions>>().Value.BackChannelLogoutPath
            ?? "/signout-backchannel";

        return endpoints.MapPost(path, (Delegate)HandleLogoutAsync).AllowAnonymous().DisableAntiforgery();
    }

    private static async Task<IResult> HandleLogoutAsync(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-cache, no-store";

        if (!context.Request.HasFormContentType)
        {
            return Results.BadRequest();
        }

        var form = await context.Request.ReadFormAsync(context.RequestAborted).ConfigureAwait(false);
        var token = form["logout_token"].ToString();
        if (string.IsNullOrEmpty(token))
        {
            return Results.BadRequest();
        }

        var oidc = context.RequestServices.GetRequiredService<IOptionsMonitor<OpenIdConnectOptions>>().Get(OpenIdConnectDefaults.AuthenticationScheme);
        var configuration = await oidc.ConfigurationManager!.GetConfigurationAsync(context.RequestAborted).ConfigureAwait(false);

        var validation = await new JsonWebTokenHandler().ValidateTokenAsync(token, new TokenValidationParameters
        {
            ValidIssuer = configuration.Issuer,
            ValidAudience = oidc.ClientId,
            IssuerSigningKeys = configuration.SigningKeys,
            ValidTypes = ["logout+jwt", "JWT"],
            ClockSkew = TimeSpan.FromMinutes(2),
        }).ConfigureAwait(false);

        var logger = context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(OpenPortalSingleLogout));
        var subject = validation.ClaimsIdentity?.FindFirst("sub")?.Value;
        var sid = validation.ClaimsIdentity?.FindFirst("sid")?.Value;

        if (!validation.IsValid
            || (string.IsNullOrEmpty(subject) && string.IsNullOrEmpty(sid))
            || validation.ClaimsIdentity?.FindFirst("jti")?.Value is not { Length: > 0 }
            || !long.TryParse(validation.ClaimsIdentity.FindFirst("iat")?.Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var issuedAt)
            || validation.ClaimsIdentity.FindFirst("nonce") is not null
            || !HasLogoutEvent(validation.ClaimsIdentity.FindFirst("events")?.Value))
        {
            LogInvalidLogoutToken(logger, validation.Exception);
            return Results.BadRequest();
        }

        var revokedAt = long.TryParse(validation.ClaimsIdentity.FindFirst("openportal_revoked_at")?.Value,
            NumberStyles.Integer, CultureInfo.InvariantCulture, out var timestamp) ? timestamp : issuedAt * 1000 + 999;
        var options = context.RequestServices.GetRequiredService<IOptions<OpenPortalClientOptions>>().Value;
        var target = string.IsNullOrEmpty(sid) ? "sub:" + subject : "sid:" + sid;
        await context.RequestServices.GetRequiredService<OpenPortalLogoutRegistry>()
            .MarkSignedOutAsync(options.Authority, options.ClientId, target, revokedAt, context.RequestAborted)
            .ConfigureAwait(false);

        LogSignedOut(logger, subject ?? sid!);

        return Results.Ok();
    }

    private static bool HasLogoutEvent(string? events)
    {
        if (string.IsNullOrEmpty(events))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(events);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(LogoutEvent, out var value) && value.ValueKind == JsonValueKind.Object;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "OpenPortal: a back-channel logout token was refused.")]
    private static partial void LogInvalidLogoutToken(ILogger logger, Exception? exception);

    [LoggerMessage(Level = LogLevel.Information, Message = "OpenPortal: user {Subject} signed out of the portal; their sessions here end.")]
    private static partial void LogSignedOut(ILogger logger, string subject);

    [LoggerMessage(Level = LogLevel.Debug, Message = "OpenPortal: the refresh token could not be revoked at sign-out.")]
    private static partial void LogRevocationFailed(ILogger logger, Exception exception);
}

/// <summary>Lets an application's own API accept the access tokens the portal issues.</summary>
public static class OpenPortalApiAuthentication
{
    private const string IntrospectionClient = "OpenPortal.Introspection";

    /// <summary>
    /// Validates the portal's access tokens (signed JWTs) with the keys its discovery document publishes: issuer,
    /// signature and lifetime, and that the token was issued to one of <paramref name="allowedClients"/> (the
    /// <c>client_id</c> claim; by default this application's own client id).
    /// </summary>
    public static AuthenticationBuilder AddOpenPortalApiAuthentication(
        this AuthenticationBuilder builder,
        Microsoft.Extensions.Configuration.IConfiguration configuration,
        string scheme = "OpenPortal.Bearer",
        params string[] allowedClients)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection(OpenPortalClientOptions.SectionName).Get<OpenPortalClientOptions>() ?? new OpenPortalClientOptions();
        var clients = allowedClients.Length > 0 ? allowedClients : [options.ClientId];
        if (options.ValidateApiTokensOnline)
        {
            if (string.IsNullOrWhiteSpace(options.ClientSecret) || string.IsNullOrWhiteSpace(options.ClientId))
            {
                throw new InvalidOperationException("Online API validation requires an OpenPortal client ID and secret.");
            }

            builder.Services.AddHttpClient(IntrospectionClient, client => client.Timeout = TimeSpan.FromSeconds(5))
                .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false });
        }

        return builder.AddJwtBearer(scheme, bearer =>
        {
            bearer.Authority = options.Authority;
            bearer.RequireHttpsMetadata = options.RequireHttpsMetadata;
            bearer.MapInboundClaims = false;

            bearer.TokenValidationParameters.ValidAudience = options.ApiAudience ?? options.ClientId;
            bearer.TokenValidationParameters.RequireAudience = !options.AllowLegacyAccessTokensWithoutAudience;
            bearer.TokenValidationParameters.NameClaimType = "name";
            bearer.TokenValidationParameters.RoleClaimType = "role";
            bearer.TokenValidationParameters.ValidTypes = ["at+jwt", "application/at+jwt"];

            bearer.Events = new Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerEvents
            {
                OnTokenValidated = context =>
                {
                    var client = context.Principal?.FindFirst("client_id")?.Value ?? context.Principal?.FindFirst("azp")?.Value;
                    if (client is null || !clients.Contains(client, StringComparer.Ordinal))
                    {
                        context.Fail("The token was issued to another application.");
                        return Task.CompletedTask;
                    }

                    return options.ValidateApiTokensOnline ? CheckTokenStatusAsync(context, options) : Task.CompletedTask;
                },
            };
        });
    }

    private static async Task CheckTokenStatusAsync(Microsoft.AspNetCore.Authentication.JwtBearer.TokenValidatedContext context, OpenPortalClientOptions options)
    {
        var cancellationToken = context.HttpContext.RequestAborted;
        var token = context.SecurityToken switch
        {
            JsonWebToken jwt => jwt.EncodedToken,
            JwtSecurityToken jwt => jwt.RawData,
            _ => null,
        };

        try
        {
            var configuration = await context.Options.ConfigurationManager!.GetConfigurationAsync(cancellationToken).ConfigureAwait(false);
            if (token is null || !Uri.TryCreate(configuration.IntrospectionEndpoint, UriKind.Absolute, out var endpoint)
                || (endpoint.Scheme != Uri.UriSchemeHttps && (options.RequireHttpsMetadata || !endpoint.IsLoopback || endpoint.Scheme != Uri.UriSchemeHttp)))
            {
                context.Fail("The authority does not advertise an eligible token introspection endpoint.");
                return;
            }

            var factory = context.HttpContext.RequestServices.GetRequiredService<IHttpClientFactory>();
            using var client = factory.CreateClient(IntrospectionClient);
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["client_id"] = options.ClientId,
                    ["client_secret"] = options.ClientSecret!,
                    ["token"] = token,
                    ["token_type_hint"] = "access_token",
                }),
            };
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var body = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
            if (body.RootElement.ValueKind != JsonValueKind.Object || !body.RootElement.TryGetProperty("active", out var active)
                || active.ValueKind != JsonValueKind.True)
            {
                context.Fail("The token is no longer active.");
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or InvalidOperationException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            context.Fail("The authority could not confirm the token status.");
        }
    }
}
