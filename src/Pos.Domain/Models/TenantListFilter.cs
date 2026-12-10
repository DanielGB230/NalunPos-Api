using Pos.Domain.Enums;

namespace Pos.Domain.Models;

/// <summary>
/// Objeto de filtro del listado de Tenants. Sustituye la lista de parámetros posicionales
/// del repositorio para que añadir un criterio nuevo no cambie la firma de <c>GetPagedAsync</c>.
/// </summary>
/// <param name="PageNumber">Página solicitada, 1-based.</param>
/// <param name="PageSize">Tamaño de página ya validado por la capa de aplicación.</param>
/// <param name="SearchTerm">Término de búsqueda por nombre o documento fiscal.</param>
/// <param name="Status">Estado exacto del tenant, o <c>null</c> para no filtrar.</param>
/// <param name="CreatedFrom">Límite inferior inclusivo del rango de creación (UTC).</param>
/// <param name="CreatedTo">Límite superior EXCLUSIVO del rango de creación (UTC).</param>
/// <param name="Sort">Orden determinista con desempate por <c>Id</c>.</param>
public sealed record TenantListFilter(
    int PageNumber = 1,
    int PageSize = 10,
    string? SearchTerm = null,
    TenantStatus? Status = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null,
    TenantListSort Sort = TenantListSort.CreatedDesc);
