using Asp.Versioning;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Extensions;
using Pos.Application.AI.DTOs;
using Pos.Application.AI.Queries;

namespace Pos.Api.Controllers.Tenant;

[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/demand-forecast")]
[EnableRateLimiting("GlobalApiPolicy")]
public class DemandForecastController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public DemandForecastController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<GetDemandForecastQuery>]
    [HttpGet("{productId:guid}")]
    [ProducesResponseType(typeof(DemandForecastDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetDemandForecast(
        Guid productId,
        [FromQuery] int daysAhead = 30,
        CancellationToken cancellationToken = default)
    {
        var query = new GetDemandForecastQuery(ProductId: productId, DaysAhead: daysAhead);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }
}
