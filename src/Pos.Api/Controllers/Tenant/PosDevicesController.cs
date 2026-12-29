using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.PosDevices.Commands;
using Pos.Application.PosDevices.DTOs;
using Pos.Application.PosDevices.Queries;

namespace Pos.Api.Controllers.Tenant;

[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/pos-devices")]
[EnableRateLimiting("GlobalApiPolicy")]
public class PosDevicesController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public PosDevicesController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<GetPosDevicesByBranchQuery>]
    [HttpGet("branch/{branchId:guid}")]
    [ProducesResponseType(typeof(IReadOnlyList<PosDeviceDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PosDeviceDto>>> GetPosDevicesByBranch(
        Guid branchId,
        CancellationToken cancellationToken)
    {
        var query = new GetPosDevicesByBranchQuery(BranchId: branchId);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return Ok(result);
    }

    [UseCase<GetPosDeviceByIdQuery>]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(PosDeviceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetPosDeviceById(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetPosDeviceByIdQuery(Id: id);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<RegisterPosDeviceCommand>]
    [HttpPost]
    [ProducesResponseType(typeof(PosDeviceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RegisterPosDevice(
        [FromBody] RegisterPosDeviceRequest request,
        CancellationToken cancellationToken)
    {
        var command = new RegisterPosDeviceCommand(
            BranchId: request.BranchId,
            Name: request.Name,
            SerialNumber: request.SerialNumber);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, nameof(GetPosDeviceById), d => d.Id);
    }

    [UseCase<PingPosDeviceCommand>]
    [HttpPost("{id:guid}/ping")]
    [ProducesResponseType(typeof(PosDeviceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> PingPosDevice(Guid id, CancellationToken cancellationToken)
    {
        var command = new PingPosDeviceCommand(Id: id);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result);
    }
}
