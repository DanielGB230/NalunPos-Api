using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Contracts.Responses;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Platform.Outbox.Commands;
using Pos.Application.Platform.Outbox.Queries;

using Pos.Domain.Common;

namespace Pos.Api.Controllers.Platform;

/// <summary>
/// Controlador de plataforma para inspeccionar y reactivar mensajes Dead-Letter del Outbox.
/// Exclusivo para usuarios con rol SuperAdmin.
/// Ultra-delgado: Delega el 100% de la ejecución a IDispatcher.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/platform/outbox/dead-letter")]
[Authorize(Roles = PlatformRoles.SuperAdmin)]
[EnableRateLimiting("SensitiveOperationsPolicy")]
public class OutboxDeadLetterController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public OutboxDeadLetterController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>
    /// Consulta los mensajes del Outbox transaccional que se encuentran en estado Dead-Letter con paginación estándar.
    /// </summary>
    [UseCase<GetDeadLetterMessagesQuery>]
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<DeadLetterMessageResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<DeadLetterMessageResponse>>> GetDeadLetterMessages(
        [FromQuery] GetDeadLetterMessagesRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetDeadLetterMessagesQuery(
            PageNumber: request?.PageNumber ?? 1,
            PageSize: request?.PageSize ?? 50);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result, paged => new PagedResult<DeadLetterMessageResponse>(
            paged.Items.Select(m => new DeadLetterMessageResponse(
                m.Id,
                m.TenantId,
                m.Type,
                m.Content,
                m.OccurredOnUtc,
                m.RetryCount,
                m.Error)).ToList(),
            paged.PageNumber,
            paged.PageSize,
            paged.TotalCount));
    }

    /// <summary>
    /// Reactiva una lista de mensajes en Dead-Letter para su reprocesamiento en el Outbox transaccional.
    /// </summary>
    [UseCase<ReprocessDeadLetterMessagesCommand>]
    [HttpPost("reprocess")]
    [ProducesResponseType(typeof(ReprocessDeadLetterMessagesResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<ReprocessDeadLetterMessagesResponse>> ReprocessDeadLetterMessages(
        [FromBody] ReprocessDeadLetterMessagesRequest request,
        CancellationToken cancellationToken = default)
    {
        var command = new ReprocessDeadLetterMessagesCommand(MessageIds: request?.MessageIds ?? Array.Empty<Guid>());

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result, count => new ReprocessDeadLetterMessagesResponse(count));
    }
}
