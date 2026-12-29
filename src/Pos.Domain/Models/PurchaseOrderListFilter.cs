using Pos.Domain.Enums;

namespace Pos.Domain.Models;

/// <summary>
/// Objeto de filtro del listado de Órdenes de Compra. Sustituye la lista de parámetros
/// posicionales del repositorio para que añadir un criterio nuevo no cambie la firma de
/// <c>GetPagedAsync</c>.
/// </summary>
/// <param name="PageNumber">Página solicitada, 1-based.</param>
/// <param name="PageSize">Tamaño de página ya validado por la capa de aplicación.</param>
/// <param name="SearchTerm">Término de búsqueda por número de orden o nombre del proveedor. Los comodines SQL se escapan.</param>
/// <param name="Status">Estado exacto de la orden, o <c>null</c> para no filtrar.</param>
/// <param name="SupplierId">Proveedor exacto, o <c>null</c>/<c>Guid.Empty</c> para no filtrar.</param>
/// <param name="WarehouseId">Almacén destino exacto, o <c>null</c>/<c>Guid.Empty</c> para no filtrar.</param>
/// <param name="CreatedFrom">Límite inferior inclusivo del rango de creación (UTC).</param>
/// <param name="CreatedTo">Límite superior EXCLUSIVO del rango de creación (UTC).</param>
public sealed record PurchaseOrderListFilter(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    PurchaseOrderStatus? Status = null,
    Guid? SupplierId = null,
    Guid? WarehouseId = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null);
