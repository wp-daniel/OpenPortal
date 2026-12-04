using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Application.Contracts;
using OpenPortal.SharedKernel.Messaging;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace OpenPortal.Web.Oidc;

/// <summary>
/// OpenID Connect Back-Channel Logout 1.0: when a user's portal session ends, every application they signed in to
/// that registered a back-channel logout URI receives a signed logout token, so it ends its own session too (single
/// logout). Delivery goes through the outbox, so an application that is briefly down still hears about it.
/// </summary>
public sealed class BackChannelLogoutNotifier : IApplicationSessionLogout
{
    internal const string IssuerProperty = "openportal_issuer";
    internal const string SessionClaim = "sid";
    private readonly IOpenIddictAuthorizationManager _authorizations;
    private readonly IOpenIddictApplicationManager _applications;
    private readonly IOpenIddictTokenManager _tokens;
    private readonly IOutbox _outbox;
    private readonly IHttpContextAccessor _httpContext;
    private readonly IOptionsMonitor<OpenIddictServerOptions> _server;
    private readonly TimeProvider _time;
    private readonly OidcServerOptions _oidc;

    public BackChannelLogoutNotifier(
        IOpenIddictAuthorizationManager authorizations,
        IOpenIddictApplicationManager applications,
        IOpenIddictTokenManager tokens,
        IOutbox outbox,
        IHttpContextAccessor httpContext,
        IOptionsMonitor<OpenIddictServerOptions> server,
        TimeProvider time,
        OidcServerOptions oidc)
    {
        _authorizations = authorizations;
        _applications = applications;
        _tokens = tokens;
        _outbox = outbox;
        _httpContext = httpContext;
        _server = server;
        _time = time;
        _oidc = oidc;
    }

    internal static string SessionId(string sessionKey) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sessionKey)));

    public async Task SignOutAsync(Guid userId, string? sessionKey, CancellationToken cancellationToken)
    {
        if (sessionKey is null)
        {
            await NotifyAsync(userId.ToString(), null, cancellationToken).ConfigureAwait(false);
            return;
        }

        await CloseSessionsAsync(userId, [sessionKey], cancellationToken).ConfigureAwait(false);
        await NotifyAsync(userId.ToString(), null, legacyOnly: true, cancellationToken).ConfigureAwait(false);
    }

    private Task NotifyAsync(string? subject, string? clientKey, CancellationToken cancellationToken) =>
        NotifyAsync(subject, clientKey, legacyOnly: false, cancellationToken);

    private async Task NotifyAsync(string? subject, string? clientKey, bool legacyOnly, CancellationToken cancellationToken)
    {
        var messages = await PrepareAsync(subject, clientKey, legacyOnly, cancellationToken).ConfigureAwait(false);
        await _outbox.EnqueueAsync(messages, cancellationToken).ConfigureAwait(false);
    }

    public Task<IReadOnlyList<OutboxMessageDraft>> PrepareAsync(string? subject, string? clientKey, CancellationToken cancellationToken) =>
        PrepareAsync(subject, clientKey, legacyOnly: false, cancellationToken);

    private async Task<IReadOnlyList<OutboxMessageDraft>> PrepareAsync(
        string? subject, string? clientKey, bool legacyOnly, CancellationToken cancellationToken)
    {
        if (subject is null && clientKey is null)
        {
            return [];
        }

        var revokedAt = _time.GetUtcNow();
        var notified = new HashSet<(string Issuer, string ClientId, string Subject)>();
        var messages = new List<OutboxMessageDraft>();

        await foreach (var authorization in _authorizations.FindAsync(subject, clientKey, Statuses.Valid, type: null,
                           scopes: null, cancellationToken).ConfigureAwait(false))
        {
            var message = await CreatePayloadAsync(authorization, revokedAt, sid: null, cancellationToken, legacyOnly).ConfigureAwait(false);
            if (message is null || !notified.Add((message.Issuer, message.ClientId, message.Subject)))
            {
                continue;
            }

            messages.Add(Draft(message));
        }

        return messages;
    }

    public async Task CloseSessionsAsync(Guid userId, IReadOnlyCollection<string> sessionKeys, CancellationToken cancellationToken)
    {
        if (sessionKeys.Count == 0)
        {
            return;
        }

        var sessions = sessionKeys.Select(SessionId).ToHashSet(StringComparer.Ordinal);
        var revokedAt = _time.GetUtcNow();
        var authorizations = new List<object>();
        var notified = new HashSet<(string Issuer, string ClientId, string Sid)>();
        var messages = new List<OutboxMessageDraft>();
        await foreach (var authorization in _authorizations.FindAsync(userId.ToString(), client: null, Statuses.Valid,
                           AuthorizationTypes.AdHoc, scopes: null, cancellationToken).ConfigureAwait(false))
        {
            var properties = await _authorizations.GetPropertiesAsync(authorization, cancellationToken).ConfigureAwait(false);
            if (Property(properties, SessionClaim) is not { } sid || !sessions.Contains(sid))
            {
                continue;
            }

            authorizations.Add(authorization);
            var message = await CreatePayloadAsync(authorization, revokedAt, sid, cancellationToken).ConfigureAwait(false);
            if (message is not null && notified.Add((message.Issuer, message.ClientId, sid)))
            {
                messages.Add(Draft(message));
            }
        }

        await _outbox.EnqueueAsync(messages, cancellationToken).ConfigureAwait(false);
        foreach (var authorization in authorizations)
        {
            await _authorizations.TryRevokeAsync(authorization, cancellationToken).ConfigureAwait(false);
            var id = await _authorizations.GetIdAsync(authorization, cancellationToken).ConfigureAwait(false);
            await _tokens.RevokeByAuthorizationIdAsync(id!, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<BackChannelLogoutPayload?> CreatePayloadAsync(
        object authorization, DateTimeOffset revokedAt, string? sid, CancellationToken cancellationToken, bool legacyOnly = false)
    {
        if (await _authorizations.GetSubjectAsync(authorization, cancellationToken).ConfigureAwait(false) is not { } subject
            || await _authorizations.GetApplicationIdAsync(authorization, cancellationToken).ConfigureAwait(false) is not { } key
            || await _applications.FindByIdAsync(key, cancellationToken).ConfigureAwait(false) is not { } application
            || await _applications.GetClientIdAsync(application, cancellationToken).ConfigureAwait(false) is not { } clientId)
        {
            return null;
        }

        var properties = await _applications.GetPropertiesAsync(application, cancellationToken).ConfigureAwait(false);
        if (legacyOnly && (_oidc.SessionLogoutClients.Contains(clientId, StringComparer.Ordinal)
            || properties.TryGetValue(OidcApplicationProperties.SessionLogout, out var scoped)
            && scoped.ValueKind == JsonValueKind.True))
        {
            return null;
        }

        var authorizationProperties = await _authorizations.GetPropertiesAsync(authorization, cancellationToken).ConfigureAwait(false);
        var issuer = Property(authorizationProperties, IssuerProperty) ?? Issuer();
        return issuer is not null && Property(properties, BackChannelLogoutHandler.LogoutUriProperty) is { Length: > 0 } uri
            ? new BackChannelLogoutPayload(issuer, clientId, subject, uri, revokedAt, sid)
            : null;
    }

    private static string? Property(IReadOnlyDictionary<string, JsonElement> properties, string key) =>
        properties.TryGetValue(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static OutboxMessageDraft Draft(BackChannelLogoutPayload payload) =>
        new(BackChannelLogoutHandler.MessageType, JsonSerializer.Serialize(payload), $"{payload.ClientId}: {payload.LogoutUri}");

    /// <summary>The issuer the tokens name: the configured one, else this request's base address (as OpenIddict does).</summary>
    internal string? Issuer()
    {
        if (_server.CurrentValue.Issuer is { } configured)
        {
            return configured.AbsoluteUri;
        }

        var request = _httpContext.HttpContext?.Request;

        return request is null ? null : $"{request.Scheme}://{request.Host}{request.PathBase}/";
    }
}

public sealed record BackChannelLogoutPayload(
    string Issuer, string ClientId, string Subject, string LogoutUri, DateTimeOffset? RevokedAt = null, string? Sid = null);

/// <summary>Signs a fresh logout token for each attempt and posts it to the application (outbox type <c>backchannel_logout</c>).</summary>
public sealed partial class BackChannelLogoutHandler : IOutboxHandler
{
    public const string MessageType = "backchannel_logout";

    public const string HttpClientName = "OpenPortal.BackChannelLogout";

    public const string LogoutUriProperty = OidcApplicationProperties.BackChannelLogoutUri;

    private const string LogoutEvent = "http://schemas.openid.net/event/backchannel-logout";

    private readonly IHttpClientFactory _http;
    private readonly IOptionsMonitor<OpenIddictServerOptions> _server;
    private readonly TimeProvider _time;

    public BackChannelLogoutHandler(IHttpClientFactory http, IOptionsMonitor<OpenIddictServerOptions> server, TimeProvider time)
    {
        _http = http;
        _server = server;
        _time = time;
    }

    public string Type => MessageType;

    public async Task HandleAsync(string payload, CancellationToken cancellationToken)
    {
        var message = JsonSerializer.Deserialize<BackChannelLogoutPayload>(payload)
            ?? throw new OutboxPermanentFailureException("The queued logout notice is empty.");

        var token = CreateLogoutToken(message);

        using var client = _http.CreateClient(HttpClientName);
        using var content = new FormUrlEncodedContent([new KeyValuePair<string, string>("logout_token", token)]);
        using var response = await client.PostAsync(new Uri(message.LogoutUri), content, cancellationToken).ConfigureAwait(false);

        // 200 is what the specification asks for; any 2xx means the application took it.
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"The application answered {(int)response.StatusCode} to the logout token.", null, response.StatusCode);
        }
    }

    /// <summary>
    /// The logout token (section 2.4): iss, aud, iat, exp, jti, sub and the logout event, never a nonce, signed with
    /// the portal's token signing key and typed <c>logout+jwt</c>.
    /// </summary>
    public string CreateLogoutToken(BackChannelLogoutPayload message)
    {
        ArgumentNullException.ThrowIfNull(message);

        var credentials = _server.CurrentValue.SigningCredentials.FirstOrDefault()
            ?? throw new InvalidOperationException("The OpenID Connect server has no signing key.");

        var now = _time.GetUtcNow();

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = message.Issuer,
            Audience = message.ClientId,
            IssuedAt = now.UtcDateTime,
            NotBefore = now.UtcDateTime,
            Expires = now.AddMinutes(2).UtcDateTime,
            SigningCredentials = credentials,
            TokenType = "logout+jwt",
            Subject = new ClaimsIdentity([new Claim(Claims.Subject, message.Subject)]),
            Claims = new Dictionary<string, object>
            {
                [Claims.JwtId] = Guid.NewGuid().ToString("N"),
                ["openportal_revoked_at"] = (message.RevokedAt ?? now).ToUnixTimeMilliseconds(),
                ["events"] = new Dictionary<string, object> { [LogoutEvent] = new Dictionary<string, object>() },
            },
        };

        if (message.Sid is { } sid)
        {
            descriptor.Claims[BackChannelLogoutNotifier.SessionClaim] = sid;
        }

        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(descriptor);
    }
}
