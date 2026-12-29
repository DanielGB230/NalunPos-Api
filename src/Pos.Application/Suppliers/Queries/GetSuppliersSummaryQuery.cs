using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Suppliers.DTOs;

namespace Pos.Application.Suppliers.Queries;

/// <summary>
/// Query del resumen agregado de Proveedores del tenant actual.
/// Comparte el permiso de lectura del listado y no tiene parámetros de entrada.
/// </summary>
[RequiresTenant]
[HasPermission(Permissions.Suppliers.View)]
public record GetSuppliersSummaryQuery : IQuery<SupplierSummaryDto>;
