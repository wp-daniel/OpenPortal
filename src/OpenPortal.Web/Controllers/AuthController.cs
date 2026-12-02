using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using OpenPortal.Web.Security;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Identity.Application.Abstractions;
using OpenPortal.Identity.Application.Contracts;
using OpenPortal.SharedKernel.Results;
using OpenPortal.Web.Infrastructure;

using OpenPortal.Web.Authorization;
using OpenPortal.Web.Oidc;
using OpenPortal.Web.Operations;

namespace OpenPortal.Web.Controllers;

/// <summary>
/// Sign-in, sign-out and session inspection.
/// <para>
/// Deliberately anonymous: these are the endpoints an unauthenticated caller reaches.
/// </para>
/// </summary>
[ApiController]
[Route("api/auth")]
[AllowAnonymous]
[AllowDuringTwoFactorSetup]
[Produces("application/json")]
public sealed class AuthController : ControllerBase
{
    private readonly IAuthenticationService _authentication;
    private readonly IAntiforgery _antiforgery;
    private readonly BackChannelLogoutNotifier _logout;
    private readonly ICurrentUser _currentUser;
    private readonly IOrganizationAutoJoin _autoJoin;

    public AuthController(
        IAuthenticationService authentication,
        IAntiforgery antiforgery,
        BackChannelLogoutNotifier logout,
        ICurrentUser currentUser,
        IOrganizationAutoJoin autoJoin)
    {
        _autoJoin = autoJoin;
        _logout = logout;
        _currentUser = currentUser;
        _authentication = authentication;
        _antiforgery = antiforgery;
    }

    /// <summary>
    /// Issues an antiforgery token for this browser session.
    /// <para>
    /// Every unsafe request is validated against one of these, including sign-in, so the client must call
    /// this before its first POST. Calling it is what writes the token cookie; the returned value is what
    /// goes in the <c>X-XSRF-TOKEN</c> header.
    /// </para>
    /// </summary>
    [HttpGet("antiforgery")]
    [ProducesResponseType<AntiforgeryTokenDto>(StatusCodes.Status200OK)]
    public ActionResult<AntiforgeryTokenDto> GetAntiforgeryToken()
    {
        var tokens = _antiforgery.GetAndStoreTokens(HttpContext);

        // GetAndStoreTokens can legitimately return no request token only if the host disabled the default
        // generator, which would leave every unsafe request unverifiable. Fail loudly rather than returning
        // an empty token the client would send forever.
        return string.IsNullOrEmpty(tokens.RequestToken)
            ? throw new InvalidOperationException(
                "Antiforgery is configured without a request token generator, so no unsafe request can be validated.")
            : Ok(new AntiforgeryTokenDto(tokens.RequestToken, AntiforgeryDefaults.HeaderName));
    }

    /// <summary>Establishes a session from email and password.</summary>
    [HttpPost("login")]
    [EnableRateLimiting(RateLimitPolicies.SignIn)]
    [ProducesResponseType<SessionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SessionDto>> LoginAsync(
        [FromBody] LoginRequest request,
        CancellationToken cancellationToken)
    {
        var signedIn = await _authentication.SignInAsync(request, cancellationToken).ConfigureAwait(false);
        if (signedIn.IsFailure)
        {
            return ProblemResults.FromResult(HttpContext, signedIn);
        }

        // The response carries the session the cookie now represents, so the client can render the signed-in
        // state without a second round trip. The fallback is unreachable in practice: GetSessionAsync already
        // converts every failure it can anticipate into an anonymous session. It stays because the endpoint
        // promises "always 200" and a client polling it has no way to recover from a 500.
        return await SignedInSessionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The session just established, after joining the organizations whose verified domain matches the account's
    /// confirmed address (and that let people join by it).
    /// </summary>
    private async Task<ActionResult<SessionDto>> SignedInSessionAsync(CancellationToken cancellationToken)
    {
        var session = await _authentication.GetSessionAsync(cancellationToken).ConfigureAwait(false);

        if (session is { IsSuccess: true, Value.User: { } user })
        {
            await _autoJoin.JoinByEmailDomainAsync(user.Id, cancellationToken).ConfigureAwait(false);
        }

        return Ok(WithBuildVersion(session));
    }

    /// <summary>
    /// Completes a sign-in that <c>login</c> answered with <c>identity.two_factor_required</c>, using a code
    /// from the authenticator app or a recovery code.
    /// </summary>
    [HttpPost("login/two-factor")]
    [EnableRateLimiting(RateLimitPolicies.SignIn)]
    [ProducesResponseType<SessionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SessionDto>> LoginWithTwoFactorAsync(
        [FromBody] TwoFactorLoginRequest request,
        CancellationToken cancellationToken)
    {
        var signedIn = await _authentication.SignInWithTwoFactorAsync(request, cancellationToken).ConfigureAwait(false);
        if (signedIn.IsFailure)
        {
            return ProblemResults.FromResult(HttpContext, signedIn);
        }

        return await SignedInSessionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// The options for <c>navigator.credentials.get()</c> (a JSON object, passed on as is): a fresh challenge any
    /// passkey of this portal can answer.
    /// </summary>
    [HttpPost("passkey/options")]
    [EnableRateLimiting(RateLimitPolicies.SignIn)]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> PasskeyOptionsAsync(CancellationToken cancellationToken)
    {
        var options = await _authentication.PasskeyRequestOptionsAsync(cancellationToken).ConfigureAwait(false);

        return options.IsSuccess ? Content(options.Value, "application/json") : ProblemResults.FromResult(HttpContext, options);
    }

    /// <summary>Establishes a session with a passkey (no password, no code: the passkey is both factors).</summary>
    [HttpPost("login/passkey")]
    [EnableRateLimiting(RateLimitPolicies.SignIn)]
    [ProducesResponseType<SessionDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    public async Task<ActionResult<SessionDto>> LoginWithPasskeyAsync(
        [FromBody] PasskeySignInRequest request,
        CancellationToken cancellationToken)
    {
        var signedIn = await _authentication.SignInWithPasskeyAsync(request, cancellationToken).ConfigureAwait(false);
        if (signedIn.IsFailure)
        {
            return ProblemResults.FromResult(HttpContext, signedIn);
        }

        return await SignedInSessionAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Terminates the session and clears its cookie.</summary>
    [HttpPost("logout")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> LogoutAsync(CancellationToken cancellationToken)
    {
        // Signing out of the portal signs out of the applications too (back-channel logout); a support session
        // ends only itself.
        if (_currentUser.UserId is { } userId && _currentUser.ImpersonatorId is null)
        {
            await _logout.SignOutAsync(userId, _currentUser.SessionId, cancellationToken).ConfigureAwait(false);
        }

        await _authentication.SignOutAsync(cancellationToken).ConfigureAwait(false);

        return NoContent();
    }

    /// <summary>
    /// Reports the current session. Always 200, including for anonymous callers, so the client can use it as
    /// the single source of truth on whether anyone is signed in.
    /// </summary>
    [HttpGet("session")]
    [ProducesResponseType<SessionDto>(StatusCodes.Status200OK)]
    public async Task<ActionResult<SessionDto>> GetSessionAsync(CancellationToken cancellationToken)
    {
        var session = await _authentication.GetSessionAsync(cancellationToken).ConfigureAwait(false);

        return Ok(WithBuildVersion(session));
    }

    private SessionDto WithBuildVersion(Result<SessionDto> session) =>
        (session.IsSuccess ? session.Value : SessionDto.AnonymousFor(_authentication.PasswordPolicy))
        with { BuildVersion = PortalBuild.DisplayVersion };
}
