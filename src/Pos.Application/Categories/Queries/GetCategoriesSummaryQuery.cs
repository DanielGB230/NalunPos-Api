using Pos.Application.Categories.DTOs;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;

namespace Pos.Application.Categories.Queries;

/// <summary>
/// Query del resumen agregado de Categorías del tenant actual.
/// Comparte el permiso de lectura del listado y no tiene parámetros de entrada.
/// </summary>
[RequiresTenant]
[HasPermission(Permissions.Categories.View)]
public record GetCategoriesSummaryQuery : IQuery<CategorySummaryDto>;
