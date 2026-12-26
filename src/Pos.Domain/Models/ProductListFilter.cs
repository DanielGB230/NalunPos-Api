namespace Pos.Domain.Models;

/// <summary>
/// Objeto de filtro del listado de Productos. Sustituye la lista de parámetros posicionales
/// del repositorio para que añadir un criterio nuevo no cambie la firma de <c>GetPagedAsync</c>.
/// </summary>
/// <param name="PageNumber">Página solicitada, 1-based.</param>
/// <param name="PageSize">Tamaño de página ya validado por la capa de aplicación.</param>
/// <param name="SearchTerm">Término de búsqueda por nombre, SKU, descripción o marca. Los comodines SQL se escapan.</param>
/// <param name="CategoryId">Categoría exacta, o <c>null</c>/<c>Guid.Empty</c> para no filtrar.</param>
/// <param name="IsActive">Estado exacto del producto, o <c>null</c> para no filtrar.</param>
/// <param name="CreatedFrom">Límite inferior inclusivo del rango de creación (UTC).</param>
/// <param name="CreatedTo">Límite superior EXCLUSIVO del rango de creación (UTC).</param>
public sealed record ProductListFilter(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    Guid? CategoryId = null,
    bool? IsActive = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null);
