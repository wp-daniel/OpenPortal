using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using OpenPortal.Access.Application.Abstractions;
using OpenPortal.Access.Application.Contracts;
using OpenPortal.SharedKernel.Results;
using OpenPortal.Web.Authorization;
using OpenPortal.Web.Infrastructure;

namespace OpenPortal.Web.Controllers;

/// <summary>Management of user groups, for administrators and holders of the groups page.</summary>
[ApiController]
[Route("api/admin/groups")]
[Authorize]
[Produces("application/json")]
public sealed class AdminGroupsController : ControllerBase
{
    private readonly IGroupService _groups;

    public AdminGroupsController(IGroupService groups)
    {
        _groups = groups;
    }

    [RequirePortalPage(PortalPages.Groups, PortalPages.Access, PortalPages.AccessReviews)]
    [HttpGet]
    [ProducesResponseType<IReadOnlyList<GroupSummaryDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<IReadOnlyList<GroupSummaryDto>>> ListAsync(
        [FromQuery] string? search,
        [FromQuery] int skip,
        [FromQuery] int? take,
        CancellationToken cancellationToken) =>
        ListSlices.Respond(this, await _groups.ListAsync(new ListSlice(search, skip, take), cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Groups)]
    [HttpGet("{groupId:guid}")]
    [ProducesResponseType<GroupDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<GroupDetailDto>> GetAsync(Guid groupId, CancellationToken cancellationToken) =>
        Respond(await _groups.GetAsync(groupId, cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Groups)]
    [HttpPost]
    [ProducesResponseType<GroupDetailDto>(StatusCodes.Status201Created)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<GroupDetailDto>> CreateAsync(
        [FromBody] SaveGroupRequest request,
        CancellationToken cancellationToken)
    {
        var created = await _groups.CreateAsync(request, cancellationToken).ConfigureAwait(false);
        if (created.IsFailure)
        {
            return ProblemResults.FromResult(HttpContext, created);
        }

        return CreatedAtAction(nameof(GetAsync), new { groupId = created.Value.Id }, created.Value);
    }

    [RequirePortalPage(PortalPages.Groups)]
    [HttpPut("{groupId:guid}")]
    [ProducesResponseType<GroupDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    public async Task<ActionResult<GroupDetailDto>> UpdateAsync(
        Guid groupId,
        [FromBody] SaveGroupRequest request,
        CancellationToken cancellationToken) =>
        Respond(await _groups.UpdateAsync(groupId, request, cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Groups)]
    [HttpDelete("{groupId:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> DeleteAsync(Guid groupId, CancellationToken cancellationToken)
    {
        var deleted = await _groups.DeleteAsync(groupId, cancellationToken).ConfigureAwait(false);

        return deleted.IsSuccess ? NoContent() : ProblemResults.FromResult(HttpContext, deleted);
    }

    /// <summary>Adds a member, until <c>expiresAtUtc</c> when given (temporary membership). Idempotent.</summary>
    [RequirePortalPage(PortalPages.Groups)]
    [HttpPut("{groupId:guid}/members/{userId:guid}")]
    [ProducesResponseType<GroupDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<GroupDetailDto>> AddMemberAsync(
        Guid groupId,
        Guid userId,
        [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] GroupMemberRequest? request,
        CancellationToken cancellationToken) =>
        Respond(await _groups.AddMemberAsync(groupId, userId, cancellationToken, request?.ExpiresAtUtc).ConfigureAwait(false));

    /// <summary>Puts another group inside this one: its members get what this group is given. Refuses cycles.</summary>
    [RequirePortalPage(PortalPages.Groups)]
    [HttpPut("{groupId:guid}/subgroups/{childGroupId:guid}")]
    [ProducesResponseType<GroupDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<GroupDetailDto>> AddSubgroupAsync(Guid groupId, Guid childGroupId, CancellationToken cancellationToken) =>
        Respond(await _groups.AddSubgroupAsync(groupId, childGroupId, cancellationToken).ConfigureAwait(false));

    [RequirePortalPage(PortalPages.Groups)]
    [HttpDelete("{groupId:guid}/subgroups/{childGroupId:guid}")]
    [ProducesResponseType<GroupDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<GroupDetailDto>> RemoveSubgroupAsync(Guid groupId, Guid childGroupId, CancellationToken cancellationToken) =>
        Respond(await _groups.RemoveSubgroupAsync(groupId, childGroupId, cancellationToken).ConfigureAwait(false));

    /// <summary>Removes a member. Idempotent.</summary>
    [RequirePortalPage(PortalPages.Groups)]
    [HttpDelete("{groupId:guid}/members/{userId:guid}")]
    [ProducesResponseType<GroupDetailDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<GroupDetailDto>> RemoveMemberAsync(Guid groupId, Guid userId, CancellationToken cancellationToken) =>
        Respond(await _groups.RemoveMemberAsync(groupId, userId, cancellationToken).ConfigureAwait(false));

    private ActionResult<T> Respond<T>(Result<T> result) =>
        result.IsSuccess ? Ok(result.Value) : ProblemResults.FromResult(HttpContext, result);
}
