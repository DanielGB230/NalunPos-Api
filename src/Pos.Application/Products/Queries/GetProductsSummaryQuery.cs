using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Products.DTOs;

namespace Pos.Application.Products.Queries;

/// <summary>
/// Query del resumen agregado de Productos del tenant actual.
/// Comparte el permiso de lectura del listado y no tiene parámetros de entrada.
/// </summary>
[RequiresTenant]
[HasPermission(Permissions.Products.View)]
public record GetProductsSummaryQuery : IQuery<ProductSummaryDto>;
