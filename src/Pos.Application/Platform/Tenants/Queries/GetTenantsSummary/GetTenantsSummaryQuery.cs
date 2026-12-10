using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Platform.Tenants.DTOs;

namespace Pos.Application.Platform.Tenants.Queries.GetTenantsSummary;

/// <summary>
/// Query del resumen agregado de Tenants de la plataforma.
/// Comparte el permiso de lectura del listado y no tiene parámetros de entrada.
/// </summary>
[HasPermission(Permissions.Platform.Tenants.View)]
public record GetTenantsSummaryQuery : IQuery<TenantSummaryDto>;
