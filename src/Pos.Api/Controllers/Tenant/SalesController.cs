using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Sales.Commands;
using Pos.Application.Sales.DTOs;
using Pos.Application.Sales.Queries;

namespace Pos.Api.Controllers.Tenant;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/sales")]
[EnableRateLimiting("GlobalApiPolicy")]
public class SalesController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public SalesController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<GetSalesQuery>]
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<SaleDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<PagedResult<SaleDto>>> GetSales(
        [FromQuery] GetSalesRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetSalesQuery(
            PageNumber: request.PageNumber,
            PageSize: request.PageSize,
            CustomerId: request.CustomerId,
            Status: request.Status,
            StartDate: request.StartDate,
            EndDate: request.EndDate);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return Ok(result);
    }

    [UseCase<GetSaleByIdQuery>]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(SaleDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetSaleById(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetSaleByIdQuery(Id: id);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<CreateSaleCommand>]
    [HttpPost]
    [EnableRateLimiting("PosCheckoutPolicy")]
    [ProducesResponseType(typeof(SaleDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateSale(
        [FromBody] CreateSaleRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateSaleCommand(
            ReceiptNumber: request.ReceiptNumber,
            SessionId: request.SessionId,
            CustomerId: request.CustomerId,
            LineItems: request.Items.Select(i => new CreateSaleItemDto(i.ProductId, i.ProductName, i.Quantity, i.UnitPriceAmount)).ToList(),
            TaxRatePercentage: request.TaxRatePercentage,
            Currency: request.Currency);

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, nameof(GetSaleById), s => s.Id);
    }
}
