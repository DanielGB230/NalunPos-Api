using System.Net.Mime;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.TenantSettings.DTOs;
using Pos.Application.TenantSettings.Queries.GetTenantSettings;

namespace Pos.Api.Controllers.Tenant;

/// <summary>
/// Configuración del tenant actual. Solo requiere usuario autenticado perteneciente a un tenant.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/tenant-settings")]
[Authorize]
[Produces(MediaTypeNames.Application.Json)]
[EnableRateLimiting("GlobalApiPolicy")]
public class TenantSettingsController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public TenantSettingsController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    /// <summary>
    /// Obtiene la configuración del tenant autenticado, incluida su moneda base inmutable.
    /// </summary>
    /// <param name="cancellationToken">Token de cancelación</param>
    [UseCase<GetTenantSettingsQuery>]
    [HttpGet]
    [ProducesResponseType(typeof(TenantSettingsDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetTenantSettings(CancellationToken cancellationToken = default)
    {
        var result = await _dispatcher.SendAsync(new GetTenantSettingsQuery(), cancellationToken);
        return this.ToActionResult(result);
    }
}
