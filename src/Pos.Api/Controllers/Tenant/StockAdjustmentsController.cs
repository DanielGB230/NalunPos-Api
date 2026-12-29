using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.StockAdjustments.Commands;
using Pos.Application.StockAdjustments.DTOs;

namespace Pos.Api.Controllers.Tenant;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/stock-adjustments")]
[EnableRateLimiting("GlobalApiPolicy")]
public class StockAdjustmentsController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public StockAdjustmentsController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<CreateStockAdjustmentCommand>]
    [HttpPost]
    [ProducesResponseType(typeof(StockAdjustmentDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> CreateAdjustment(
        [FromBody] CreateStockAdjustmentRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateStockAdjustmentCommand(
            WarehouseId: request.WarehouseId,
            Reason: request.Reason,
            Lines: request.Items.Select(i => new CreateStockAdjustmentLineDto(i.ProductId, i.Quantity)).ToList(),
            Notes: request.Notes);

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, a => a.Id);
    }
}
