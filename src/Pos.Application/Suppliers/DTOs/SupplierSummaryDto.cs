namespace Pos.Application.Suppliers.DTOs;

/// <summary>
/// Contadores agregados de Proveedores del tenant actual calculados en una sola consulta agrupada.
/// </summary>
/// <param name="Total">Total de proveedores del tenant actual.</param>
/// <param name="Active">Proveedores activos.</param>
/// <param name="Inactive">Proveedores inactivos.</param>
public sealed record SupplierSummaryDto(
    int Total,
    int Active,
    int Inactive);
