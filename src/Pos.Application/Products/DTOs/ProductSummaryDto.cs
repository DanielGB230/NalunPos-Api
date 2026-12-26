namespace Pos.Application.Products.DTOs;

/// <summary>
/// Contadores agregados de Productos del tenant actual calculados en una sola consulta agrupada.
/// </summary>
/// <param name="Total">Total de productos del tenant actual.</param>
/// <param name="Active">Productos activos.</param>
/// <param name="Inactive">Productos inactivos.</param>
public sealed record ProductSummaryDto(
    int Total,
    int Active,
    int Inactive);
