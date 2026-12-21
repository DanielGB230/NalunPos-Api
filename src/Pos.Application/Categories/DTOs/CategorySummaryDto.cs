namespace Pos.Application.Categories.DTOs;

/// <summary>
/// Contadores agregados de Categorías del tenant actual calculados en una sola consulta agrupada.
/// </summary>
/// <param name="Total">Total de categorías del tenant actual.</param>
/// <param name="Active">Categorías activas.</param>
/// <param name="Inactive">Categorías inactivas.</param>
/// <param name="CreatedThisMonth">Categorías creadas en el mes UTC en curso.</param>
public sealed record CategorySummaryDto(
    int Total,
    int Active,
    int Inactive,
    int CreatedThisMonth);
