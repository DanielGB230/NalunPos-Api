using System.Net.Mime;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Inventory.Commands;
using Pos.Application.Inventory.DTOs;
using Pos.Application.Inventory.Queries;

namespace Pos.Api.Controllers.Tenant;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/inventory")]
[Authorize]
[Produces(MediaTypeNames.Application.Json)]
[EnableRateLimiting("GlobalApiPolicy")]
public class InventoryController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public InventoryController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<GetInventoryStockQuery>]
    [HttpGet("stock")]
    [ProducesResponseType(typeof(PagedResult<InventoryStockItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetStock(
        [FromQuery] GetInventoryStockRequest request,
        CancellationToken cancellationToken)
    {
        var query = new GetInventoryStockQuery(
            WarehouseId: request.WarehouseId,
            SearchTerm: request.SearchTerm,
            LowStockOnly: request.LowStockOnly,
            PageNumber: request.PageNumber,
            PageSize: request.PageSize);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<GetInventoryMovementsQuery>]
    [HttpGet("movements")]
    [ProducesResponseType(typeof(PagedResult<InventoryMovementItemDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> GetMovements(
        [FromQuery] GetInventoryMovementsRequest request,
        CancellationToken cancellationToken)
    {
        var query = new GetInventoryMovementsQuery(
            ProductId: request.ProductId,
            WarehouseId: request.WarehouseId,
            MovementType: request.MovementType,
            CreatedFrom: request.CreatedFrom,
            CreatedTo: request.CreatedTo,
            PageNumber: request.PageNumber,
            PageSize: request.PageSize);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<UpdateStockMinThresholdCommand>]
    [HttpPatch("stock/{stockLevelId:guid}/min-threshold")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateMinThreshold(
        Guid stockLevelId,
        [FromBody] UpdateStockMinThresholdRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateStockMinThresholdCommand(
            StockLevelId: stockLevelId,
            MinStockThreshold: request.MinStockThreshold);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToNoContentResult(result);
    }

    [UseCase<RecordInventoryMovementCommand>]
    [HttpPost("movements")]
    [ProducesResponseType(typeof(InventoryMovementDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RecordMovement(
        [FromBody] RecordInventoryMovementRequest request,
        CancellationToken cancellationToken)
    {
        var command = new RecordInventoryMovementCommand(
            ProductId: request.ProductId,
            WarehouseId: request.WarehouseId,
            Quantity: request.Quantity,
            MovementType: request.MovementType,
            ReferenceId: request.ReferenceId,
            Notes: request.Notes);

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, m => m.Id);
    }

    [UseCase<GetProductStockQuery>]
    [HttpGet("products/{productId:guid}/stock")]
    [ProducesResponseType(typeof(ProductStockDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetProductStock(
        Guid productId,
        CancellationToken cancellationToken)
    {
        var query = new GetProductStockQuery(ProductId: productId);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<GetInventoryHistoryQuery>]
    [HttpGet("products/{productId:guid}/movements")]
    [ProducesResponseType(typeof(PagedResult<InventoryMovementDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInventoryHistory(
        Guid productId,
        [FromQuery] GetInventoryHistoryRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetInventoryHistoryQuery(
            ProductId: productId,
            WarehouseId: request.WarehouseId,
            PageNumber: request.PageNumber,
            PageSize: request.PageSize,
            StartDate: request.StartDate,
            EndDate: request.EndDate);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }
}
