using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Notifications.Commands;
using Pos.Application.Notifications.DTOs;
using Pos.Application.Notifications.Queries;

namespace Pos.Api.Controllers.Tenant;

[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/notifications")]
[EnableRateLimiting("GlobalApiPolicy")]
public class NotificationsController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public NotificationsController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<GetUserNotificationsQuery>]
    [HttpGet("user/{userId:guid}")]
    [ProducesResponseType(typeof(PagedResult<SystemNotificationDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<SystemNotificationDto>>> GetUserNotifications(
        Guid userId,
        [FromQuery] GetUserNotificationsRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetUserNotificationsQuery(
            UserId: userId,
            UnreadOnly: request.UnreadOnly ?? false,
            PageNumber: request.PageNumber,
            PageSize: request.PageSize);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return Ok(result);
    }

    [UseCase<CreateSystemNotificationCommand>]
    [HttpPost]
    [ProducesResponseType(typeof(SystemNotificationDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateNotification(
        [FromBody] CreateSystemNotificationRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateSystemNotificationCommand(
            UserId: request.UserId,
            Title: request.Title,
            Message: request.Message);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, n => n.Id);
    }

    [UseCase<MarkNotificationAsReadCommand>]
    [HttpPost("{id:guid}/read")]
    [ProducesResponseType(typeof(SystemNotificationDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkAsRead(Guid id, CancellationToken cancellationToken)
    {
        var command = new MarkNotificationAsReadCommand(Id: id);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result);
    }
}
