using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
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

    [UseCase<GetPurchaseOrdersQuery>]
    [HttpGet]
    [ProducesResponseType(typeof(Pos.Application.Common.Models.PagedResult<PurchaseOrderDto>), StatusCodes.Status200OK)]
    public async Task<IActionResult> GetPurchaseOrders(
        [FromQuery] GetPurchaseOrdersRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetPurchaseOrdersQuery(
            PageNumber: request.PageNumber,
            PageSize: request.PageSize,
            SupplierId: request.SupplierId,
            WarehouseId: request.WarehouseId,
            Status: request.Status);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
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
