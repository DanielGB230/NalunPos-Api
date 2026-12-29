using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.PurchaseOrders.Commands;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Application.PurchaseOrders.Queries;

namespace Pos.Api.Controllers.Tenant;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/purchase-orders")]
[EnableRateLimiting("GlobalApiPolicy")]
public class PurchaseOrdersController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public PurchaseOrdersController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>
    /// Obtiene la lista paginada de Órdenes de Compra del tenant actual.
    /// </summary>
    /// <remarks>
    /// Paginación validada explícitamente: pageNumber &gt;= 1 y pageSize entre 1 y 100; fuera de rango
    /// devuelve 400 con code estable. El rango de fechas es [createdFrom, createdTo): createdFrom es
    /// inclusivo y createdTo es EXCLUSIVO, ambos en UTC. La búsqueda cubre número de orden y nombre
    /// del proveedor con comodines SQL escapados. El orden es determinista (CreatedAtUtc desc, Id).
    /// </remarks>
    /// <param name="request">Filtros de paginación, búsqueda, estado, proveedor, almacén y rango de creación</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetPurchaseOrdersQuery>]
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<PurchaseOrderDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetPurchaseOrders(
        [FromQuery] GetPurchaseOrdersRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetPurchaseOrdersQuery(
            PageNumber: request.PageNumber,
            PageSize: request.PageSize,
            SearchTerm: request.SearchTerm,
            Status: request.Status,
            SupplierId: request.SupplierId,
            WarehouseId: request.WarehouseId,
            CreatedFrom: request.CreatedFrom,
            CreatedTo: request.CreatedTo);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    /// <summary>
    /// Obtiene los contadores agregados de Órdenes de Compra del tenant actual.
    /// </summary>
    /// <remarks>
    /// Una sola consulta agrupada: total y contadores por estado (Draft, Sent, PartiallyReceived,
    /// Received, Cancelled). Mismo permiso de lectura que el listado. Sin caché.
    /// </remarks>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetPurchaseOrdersSummaryQuery>]
    [HttpGet("summary")]
    [ProducesResponseType(typeof(PurchaseOrderSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PurchaseOrderSummaryDto>> GetPurchaseOrdersSummary(
        CancellationToken cancellationToken = default)
    {
        var result = await _dispatcher.SendAsync(
            new GetPurchaseOrdersSummaryQuery(),
            cancellationToken);
        return Ok(result);
    }

    [UseCase<CreatePurchaseOrderCommand>]
    [HttpPost]
    [ProducesResponseType(typeof(PurchaseOrderDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreatePurchaseOrder(
        [FromBody] CreatePurchaseOrderRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreatePurchaseOrderCommand(
            SupplierId: request.SupplierId,
            WarehouseId: request.WarehouseId,
            OrderNumber: request.OrderNumber,
            Lines: request.Items.Select(i => new CreatePurchaseOrderLineDto(i.ProductId, i.Quantity, i.UnitCostAmount, i.Currency)).ToList(),
            Notes: request.Notes);

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, p => p.Id);
    }

    [UseCase<SendPurchaseOrderCommand>]
    [HttpPatch("{id:guid}/send")]
    [ProducesResponseType(typeof(PurchaseOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> SendPurchaseOrder(Guid id, CancellationToken cancellationToken)
    {
        var command = new SendPurchaseOrderCommand(PurchaseOrderId: id);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<ReceivePurchaseOrderCommand>]
    [HttpPatch("{id:guid}/receive")]
    [ProducesResponseType(typeof(PurchaseOrderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ReceivePurchaseOrder(
        Guid id,
        [FromBody] ReceivePurchaseOrderRequest request,
        CancellationToken cancellationToken)
    {
        var command = new ReceivePurchaseOrderCommand(
            PurchaseOrderId: id,
            ReceivedLines: request.Lines.Select(l => new ReceivePurchaseOrderLineDto(l.ProductId, l.ReceivedQuantity, l.BatchNumber, l.ExpirationDate)).ToList());
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result);
    }
}
