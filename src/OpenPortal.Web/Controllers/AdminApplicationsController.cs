using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Application.Contracts;
using OpenPortal.SharedKernel.Results;
using OpenPortal.Web.Authorization;
using OpenPortal.Web.Infrastructure;
using OpenPortal.Web.Webhooks;

namespace OpenPortal.Web.Controllers;

/// <summary>Registry, for administrators and holders of the applications page, of the applications that sign in through the portal.</summary>
[ApiController]
[Route("api/admin/applications")]
[Authorize]
[Produces("application/json")]
public sealed class AdminApplicationsController : ControllerBase
{
    private readonly IApplicationRegistryService _applications;

    public AdminApplicationsController(IApplicationRegistryService applications)
    {
        _applications = applications;
    }

    /// <summary>Lists every application, waiting ones first.</summary>
    [RequirePortalPage(PortalPages.Applications, PortalPages.Groups, PortalPages.Users, PortalPages.AccessReviews)]
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<ApplicationDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<ApplicationDto>>> ListAsync(CancellationToken cancellationToken) =>
        Respond(await _applications.ListAsync(cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Applications)]
    [HttpGet("{applicationId:guid}")]
    [ProducesResponseType<ApplicationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApplicationDto>> GetAsync(Guid applicationId, CancellationToken cancellationToken) =>
        Respond(await _applications.GetAsync(applicationId, cancellationToken).ConfigureAwait(false));

    /// <summary>Registers an application by hand. The response carries its client secret, shown once.</summary>
    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost]
    [ProducesResponseType<ApplicationSecretDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApplicationSecretDto>> CreateAsync(
        [FromBody] CreateApplicationRequest request,
        CancellationToken cancellationToken)
    {
        var created = await _applications.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        if (created.IsFailure)
        {
            return ProblemResults.FromResult(HttpContext, created);
        }

        return CreatedAtAction(nameof(GetAsync), new { applicationId = created.Value.Application.Id }, created.Value);
    }

    [RequirePortalPage(PortalPages.Applications)]
    [HttpPut("{applicationId:guid}")]
    [ProducesResponseType<ApplicationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<ApplicationDto>> UpdateAsync(
        Guid applicationId,
        [FromBody] UpdateApplicationRequest request,
        CancellationToken cancellationToken) =>
        Respond(await _applications.UpdateAsync(applicationId, request, cancellationToken).ConfigureAwait(false));

    /// <summary>Approves an announced application. The response carries its client secret, shown once.</summary>
    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost("{applicationId:guid}/approve")]
    [ProducesResponseType<ApplicationSecretDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApplicationSecretDto>> ApproveAsync(Guid applicationId, CancellationToken cancellationToken) =>
        Respond(await _applications.ApproveAsync(applicationId, cancellationToken).ConfigureAwait(false));

    /// <summary>
    /// Issues a new client secret. The previous one stops working at once, or after <c>keepPreviousHours</c> so the
    /// application's servers can switch without downtime.
    /// </summary>
    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost("{applicationId:guid}/secret")]
    [ProducesResponseType<ApplicationSecretDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApplicationSecretDto>> RegenerateSecretAsync(
        Guid applicationId,
        [FromBody(EmptyBodyBehavior = Microsoft.AspNetCore.Mvc.ModelBinding.EmptyBodyBehavior.Allow)] RegenerateSecretRequest? request,
        CancellationToken cancellationToken) =>
        Respond(await _applications.RegenerateSecretAsync(applicationId, request ?? new RegenerateSecretRequest(), cancellationToken).ConfigureAwait(false));

    /// <summary>Generates the secret webhook deliveries are signed with (<c>whsec_…</c>); the previous one stops working.</summary>
    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost("{applicationId:guid}/webhook/secret")]
    [ProducesResponseType<WebhookSecretDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<WebhookSecretDto>> GenerateWebhookSecretAsync(Guid applicationId, CancellationToken cancellationToken) =>
        Respond(await _applications.GenerateWebhookSecretAsync(applicationId, cancellationToken).ConfigureAwait(false));

    /// <summary>Queues a <c>webhook.test</c> event to the application's webhook; the delivery shows in the queue.</summary>
    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost("{applicationId:guid}/webhook/test")]
    [ProducesResponseType(StatusCodes.Status202Accepted)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> TestWebhookAsync(
        Guid applicationId,
        [FromServices] IWebhookDirectory webhooks,
        [FromServices] WebhookPublisher publisher,
        CancellationToken cancellationToken)
    {
        var application = await _applications.GetAsync(applicationId, cancellationToken).ConfigureAwait(false);
        if (application.IsFailure)
        {
            return ProblemResults.FromResult(HttpContext, application);
        }

        if (await webhooks.FindAsync(application.Value.ClientId, cancellationToken).ConfigureAwait(false) is not { } target)
        {
            return ProblemResults.FromResult(HttpContext, OpenPortal.SharedKernel.Results.Result.Failure(OpenPortal.Access.Domain.AccessErrors.WebhookNotConfigured));
        }

        await publisher.PublishAsync(
                OpenPortal.Access.Domain.Applications.WebhookEventTypes.Test,
                new { message = "A test event sent from the portal." },
                [target],
                cancellationToken)
            .ConfigureAwait(false);

        return Accepted();
    }

    /// <summary>Adopts the redirect URIs the application last announced.</summary>
    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost("{applicationId:guid}/apply-manifest")]
    [ProducesResponseType<ApplicationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApplicationDto>> ApplyManifestAsync(Guid applicationId, CancellationToken cancellationToken) =>
        Respond(await _applications.ApplyManifestAsync(applicationId, cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost("{applicationId:guid}/disable")]
    [ProducesResponseType<ApplicationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApplicationDto>> DisableAsync(Guid applicationId, CancellationToken cancellationToken) =>
        Respond(await _applications.DisableAsync(applicationId, cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Applications)]
    [HttpPost("{applicationId:guid}/enable")]
    [ProducesResponseType<ApplicationDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<ApplicationDto>> EnableAsync(Guid applicationId, CancellationToken cancellationToken) =>
        Respond(await _applications.EnableAsync(applicationId, cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Applications)]
    [HttpDelete("{applicationId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteAsync(Guid applicationId, CancellationToken cancellationToken)
    {
        var deleted = await _applications.DeleteAsync(applicationId, cancellationToken).ConfigureAwait(false);

        return deleted.IsSuccess ? NoContent() : ProblemResults.FromResult(HttpContext, deleted);
    }

    private ActionResult<T> Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : ProblemResults.FromResult(HttpContext, result);
}
