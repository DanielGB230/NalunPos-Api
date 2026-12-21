namespace Pos.Domain.Models;

/// <summary>
/// Objeto de filtro del listado de Categorías. Sustituye la lista de parámetros posicionales
/// del repositorio para que añadir un criterio nuevo no cambie la firma de <c>GetPagedAsync</c>.
/// </summary>
/// <param name="PageNumber">Página solicitada, 1-based.</param>
/// <param name="PageSize">Tamaño de página ya validado por la capa de aplicación.</param>
/// <param name="SearchTerm">Término de búsqueda por nombre o descripción. Los comodines SQL se escapan.</param>
/// <param name="IsActive">Estado exacto de la categoría, o <c>null</c> para no filtrar.</param>
/// <param name="CreatedFrom">Límite inferior inclusivo del rango de creación (UTC).</param>
/// <param name="CreatedTo">Límite superior EXCLUSIVO del rango de creación (UTC).</param>
public sealed record CategoryListFilter(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    bool? IsActive = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null);
