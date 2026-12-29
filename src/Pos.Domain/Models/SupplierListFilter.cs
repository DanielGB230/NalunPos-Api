namespace Pos.Domain.Models;

/// <summary>
/// Objeto de filtro del listado de Proveedores. Sustituye la lista de parámetros posicionales
/// del repositorio para que añadir un criterio nuevo no cambie la firma de <c>GetPagedAsync</c>.
/// </summary>
/// <param name="PageNumber">Página solicitada, 1-based.</param>
/// <param name="PageSize">Tamaño de página ya validado por la capa de aplicación.</param>
/// <param name="SearchTerm">Término de búsqueda por nombre, TaxId, contacto o correo. Los comodines SQL se escapan.</param>
/// <param name="IsActive">Estado exacto del proveedor, o <c>null</c> para no filtrar.</param>
public sealed record SupplierListFilter(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    bool? IsActive = null);
