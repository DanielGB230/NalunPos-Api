using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Platform.Tenants.Commands.ActivateTenant;
using Pos.Application.Platform.Tenants.Commands.CreateTenant;
using Pos.Application.Platform.Tenants.Commands.SuspendTenant;
using Pos.Application.Platform.Tenants.Commands.UpdateTenant;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Application.Platform.Tenants.Queries.GetTenantById;
using Pos.Application.Platform.Tenants.Queries.GetTenants;
using Pos.Application.Platform.Tenants.Queries.GetTenantsSummary;
using Pos.Domain.Common;

namespace Pos.Api.Controllers.Platform;

/// <summary>
/// Controlador de Gestión de Platform (Control Plane) para Aprovisionamiento de Tenants.
/// Exclusivo para usuarios con rol SuperAdmin.
/// Ultra-delgado: Delega el 100% de la ejecución a IDispatcher.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/platform/tenants")]
[Authorize(Roles = PlatformRoles.SuperAdmin)]
[EnableRateLimiting("SensitiveOperationsPolicy")]
public class TenantsController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public TenantsController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>
    /// Obtiene la lista paginada de Tenants registradas en la plataforma.
    /// </summary>
    /// <remarks>
    /// Paginación validada explícitamente: pageNumber &gt;= 1 y pageSize entre 1 y 100; fuera de rango
    /// devuelve 400 con code estable. El rango de fechas es [createdFrom, createdTo): createdFrom es
    /// inclusivo y createdTo es EXCLUSIVO, ambos en UTC. El filtro de estado se aplica en el servidor
    /// y el orden siempre desempata por Id para que la paginación sea estable.
    /// </remarks>
    /// <param name="request">Filtros de paginación, búsqueda, estado, rango de creación y orden</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetTenantsQuery>]
    [HttpGet]
    [ProducesResponseType(typeof(PagedResult<TenantDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<PagedResult<TenantDto>>> GetTenants(
        [FromQuery] GetTenantsRequest request,
        CancellationToken cancellationToken = default)
    {
        var query = new GetTenantsQuery(
            PageNumber: request.PageNumber,
            PageSize: request.PageSize,
            SearchTerm: request.SearchTerm,
            CreatedFrom: request.CreatedFrom,
            CreatedTo: request.CreatedTo,
            Status: request.Status,
            Sort: request.Sort);

        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Obtiene los contadores agregados de Tenants de la plataforma.
    /// </summary>
    /// <remarks>
    /// Una sola consulta agrupada: total, activos, en aprovisionamiento, suspendidos y creados
    /// en el mes UTC en curso. Mismo permiso de lectura que el listado. Sin caché.
    /// </remarks>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetTenantsSummaryQuery>]
    [HttpGet("summary")]
    [ProducesResponseType(typeof(TenantSummaryDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult<TenantSummaryDto>> GetTenantsSummary(
        CancellationToken cancellationToken = default)
    {
        var result = await _dispatcher.SendAsync(new GetTenantsSummaryQuery(), cancellationToken);
        return Ok(result);
    }

    /// <summary>
    /// Aprovisiona un nuevo Tenant y crea su usuario Administrador inicial en la plataforma.
    /// </summary>
    /// <param name="request">Request con datos del tenant y credenciales del administrador inicial</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns>ID (Guid) del nuevo Tenant creado</returns>
    [UseCase<CreateTenantCommand>]
    [HttpPost]
    [ProducesResponseType(typeof(Guid), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CreateTenant(
        [FromBody] CreateTenantRequest request,
        CancellationToken cancellationToken)
    {
        var command = new CreateTenantCommand(
            Name: request.Name,
            DocumentNumber: request.DocumentNumber,
            BaseCurrency: request.BaseCurrency,
            AdminEmail: request.AdminEmail,
            AdminPassword: request.AdminPassword);

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, id => id);
    }

    /// <summary>
    /// Obtiene el detalle de un Tenant por su identificador.
    /// </summary>
    /// <param name="id">Identificador del Tenant</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetTenantByIdQuery>]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(TenantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTenantById(
        Guid id,
        CancellationToken cancellationToken)
    {
        var result = await _dispatcher.SendAsync(new GetTenantByIdQuery(Id: id), cancellationToken);
        return this.ToActionResult(result);
    }

    /// <summary>
    /// Actualiza el nombre comercial de un Tenant existente.
    /// El documento fiscal no es modificable.
    /// </summary>
    /// <param name="id">Identificador del Tenant</param>
    /// <param name="request">Request con el nuevo nombre comercial</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<UpdateTenantCommand>]
    [HttpPatch("{id:guid}")]
    [ProducesResponseType(typeof(TenantDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> UpdateTenant(
        Guid id,
        [FromBody] UpdateTenantRequest request,
        CancellationToken cancellationToken)
    {
        var result = await _dispatcher.SendAsync(
            new UpdateTenantCommand(Id: id, Name: request.Name),
            cancellationToken);
        return this.ToActionResult(result);
    }

    /// <summary>
    /// Activa o suspende un Tenant existente.
    /// El cuerpo solo admite <c>true</c> (activar) o <c>false</c> (suspender).
    /// </summary>
    /// <param name="id">Identificador del Tenant</param>
    /// <param name="request">Request con el estado destino</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns><c>true</c> si la transición se aplicó correctamente</returns>
    [UseCase<ActivateTenantCommand>]
    [UseCase<SuspendTenantCommand>]
    [HttpPatch("{id:guid}/status")]
    [ProducesResponseType(typeof(bool), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> ChangeTenantStatus(
        Guid id,
        [FromBody] ChangeStatusRequest request,
        CancellationToken cancellationToken)
    {
        var result = request.IsActive
            ? await _dispatcher.SendAsync(new ActivateTenantCommand(Id: id), cancellationToken)
            : await _dispatcher.SendAsync(new SuspendTenantCommand(Id: id), cancellationToken);

        return this.ToActionResult(result);
    }
}
