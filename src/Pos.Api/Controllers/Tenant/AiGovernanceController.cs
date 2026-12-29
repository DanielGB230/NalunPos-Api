using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.AI.Commands;
using Pos.Application.AI.DTOs;
using Pos.Application.AI.Queries;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;

namespace Pos.Api.Controllers.Tenant;

[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/ai-governance")]
[EnableRateLimiting("GlobalApiPolicy")]
public class AiGovernanceController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public AiGovernanceController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<GetPendingAgentActionsQuery>]
    [HttpGet("pending")]
    [ProducesResponseType(typeof(PagedResult<AgentActionRecordDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<AgentActionRecordDto>>> GetPendingActions(
        [FromQuery] GetPendingActionsRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetPendingAgentActionsQuery(
            PageNumber: request.PageNumber,
            PageSize: request.PageSize);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return Ok(result);
    }

    [UseCase<ProposeAgentActionCommand>]
    [HttpPost("propose")]
    [ProducesResponseType(typeof(AgentActionRecordDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ProposeAction(
        [FromBody] ProposeAgentActionRequest request,
        CancellationToken cancellationToken)
    {
        var command = new ProposeAgentActionCommand(
            AgentId: request.AgentId,
            ProposedActionType: request.ProposedActionType,
            PayloadJson: request.PayloadJson,
            RiskLevel: request.RiskLevel);

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, a => a.Id);
    }

    [UseCase<ReviewAgentActionCommand>]
    [HttpPatch("{id:guid}/review")]
    [ProducesResponseType(typeof(AgentActionRecordDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ReviewAction(
        Guid id,
        [FromBody] ReviewAgentActionRequest request,
        CancellationToken cancellationToken)
    {
        bool approve = string.Equals(request.Action, "Approve", StringComparison.OrdinalIgnoreCase);
        var command = new ReviewAgentActionCommand(RecordId: id, Approve: approve);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result);
    }
}
