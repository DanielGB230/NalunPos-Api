using System.Net.Mime;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Categories.Commands;
using Pos.Application.Categories.DTOs;
using Pos.Application.Categories.Queries;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;

namespace Pos.Api.Controllers.Tenant;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/categories")]
[Authorize]
[Produces(MediaTypeNames.Application.Json)]
[EnableRateLimiting("GlobalApiPolicy")]
public class CategoriesController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public CategoriesController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>
    /// Obtiene la lista paginada de Categorías del tenant actual.
    /// </summary>
    /// <remarks>
    /// Paginación validada explícitamente: pageNumber &gt;= 1 y pageSize entre 1 y 100; fuera de rango
    /// devuelve 400 con code estable. El rango de fechas es [createdFrom, createdTo): createdFrom es
    /// inclusivo y createdTo es EXCLUSIVO, ambos en UTC. El filtro de estado se aplica en el servidor
    /// y el orden siempre desempata por Id para que la paginación sea estable.
    /// </remarks>
    /// <param name="request">Filtros de paginación, búsqueda, estado y rango de creación</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetCategoriesQuery>]
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<CategoryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<PagedResult<CategoryDto>>> GetCategories(
        [FromQuery] GetCategoriesRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetCategoriesQuery(
            PageNumber: request.PageNumber,
            PageSize: request.PageSize,
            SearchTerm: request.SearchTerm,
            IsActive: request.IsActive,
            CreatedFrom: request.CreatedFrom,
            CreatedTo: request.CreatedTo);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Obtiene los contadores agregados de Categorías del tenant actual.
    /// </summary>
    /// <remarks>
    /// Una sola consulta agrupada: total, activas, inactivas y creadas en el mes UTC en curso.
    /// Mismo permiso de lectura que el listado. Sin caché.
    /// </remarks>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetCategoriesSummaryQuery>]
    [HttpGet("summary")]
    [ProducesResponseType(typeof(CategorySummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<CategorySummaryDto>> GetCategoriesSummary(
        CancellationToken cancellationToken = default)
    {
        var result = await _dispatcher.SendAsync(new GetCategoriesSummaryQuery(), cancellationToken);
        return Ok(result);
    }

    [UseCase<GetCategoryByIdQuery>]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(CategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetCategoryById(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetCategoryByIdQuery(Id: id);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<CreateCategoryCommand>]
    [HttpPost]
    [ProducesResponseType(typeof(CategoryDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateCategory(
        [FromBody] CreateCategoryRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateCategoryCommand(Name: request.Name, Description: request.Description);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, nameof(GetCategoryById), c => c.Id);
    }

    [UseCase<UpdateCategoryCommand>]
    [HttpPatch("{id:guid}")]
    [ProducesResponseType(typeof(CategoryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateCategory(
        Guid id,
        [FromBody] UpdateCategoryRequest request,
        CancellationToken cancellationToken)
    {
        var command = new UpdateCategoryCommand(Id: id, Name: request.Name, Description: request.Description);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<ActivateCategoryCommand>]
    [UseCase<DeactivateCategoryCommand>]
    [HttpPatch("{id:guid}/status")]
    [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeCategoryStatus(
        Guid id,
        [FromBody] ChangeStatusRequest request,
        CancellationToken cancellationToken)
    {
        if (request.IsActive)
        {
            var command = new ActivateCategoryCommand(Id: id);
            var result = await _dispatcher.SendAsync(command, cancellationToken);
            return this.ToActionResult(result);
        }
        else
        {
            var command = new DeactivateCategoryCommand(Id: id);
            var result = await _dispatcher.SendAsync(command, cancellationToken);
            return this.ToActionResult(result);
        }
    }
}
