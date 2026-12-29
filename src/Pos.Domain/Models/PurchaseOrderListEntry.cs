using Pos.Domain.Entities;

namespace Pos.Domain.Models;

/// <summary>
/// Fila del listado de Órdenes de Compra con los nombres de proveedor y almacén
/// resueltos en la misma consulta paginada (sin N+1).
/// </summary>
/// <param name="Order">Orden de compra con sus líneas.</param>
/// <param name="SupplierName">Nombre del proveedor de la orden.</param>
/// <param name="WarehouseName">Nombre del almacén destino de la orden.</param>
public sealed record PurchaseOrderListEntry(
    PurchaseOrder Order,
    string SupplierName,
    string WarehouseName);
