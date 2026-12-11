using Pos.Domain.Entities;
using Pos.Domain.Enums;

namespace Pos.Application.Inventory.DTOs;

public record InventoryMovementItemDto(
    Guid Id,
    Guid ProductId,
    string ProductName,
    string Sku,
    string? Barcode,
    Guid WarehouseId,
    string WarehouseName,
    decimal Quantity,
    InventoryMovementType MovementType,
    string MovementTypeName,
    Guid? ReferenceId,
    string? Notes,
    DateTime OccurredAtUtc,
    DateTime CreatedAtUtc)
{
    public static InventoryMovementItemDto FromProjection(
        InventoryMovement movement,
        Product product,
        Warehouse warehouse) =>
        new(
            movement.Id,
            product.Id,
            product.Name,
            product.Sku.Value,
            product.Barcode?.Value,
            warehouse.Id,
            warehouse.Name,
            movement.Quantity,
            movement.MovementType,
            movement.MovementType.ToString(),
            movement.ReferenceId,
            movement.Notes,
            movement.OccurredAtUtc,
            movement.CreatedAtUtc);
}
