using Pos.Domain.Entities;

namespace Pos.Application.Inventory.DTOs;

public record InventoryStockItemDto(
    Guid Id,
    Guid ProductId,
    string ProductName,
    string Sku,
    string? Barcode,
    Guid WarehouseId,
    string WarehouseName,
    Guid? ContainerId,
    decimal QuantityAvailable,
    decimal QuantityReserved,
    decimal TotalPhysical,
    decimal MinStockThreshold,
    bool IsBelowMinThreshold)
{
    public static InventoryStockItemDto FromProjection(
        StockLevel stockLevel,
        Product product,
        Warehouse warehouse) =>
        new(
            stockLevel.Id,
            product.Id,
            product.Name,
            product.Sku.Value,
            product.Barcode?.Value,
            warehouse.Id,
            warehouse.Name,
            stockLevel.ContainerId,
            stockLevel.QuantityAvailable,
            stockLevel.QuantityReserved,
            stockLevel.TotalPhysical,
            stockLevel.MinStockThreshold,
            stockLevel.IsBelowMinThreshold);
}
