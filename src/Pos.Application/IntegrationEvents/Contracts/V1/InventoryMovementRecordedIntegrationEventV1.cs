namespace Pos.Application.IntegrationEvents.Contracts.V1;

/// <summary>
/// Evento de integración publicado cuando se registra un asiento en el Kardex de inventario.
/// Se persiste en la tabla OutboxMessages dentro del mismo SaveChangesAsync que actualiza
/// StockLevel e inserta InventoryMovement (ADR-Inventory-001 / ADR-Inventory-003).
/// </summary>
public record InventoryMovementRecordedIntegrationEventV1(
    Guid Id,
    Guid MovementId,
    Guid ProductId,
    Guid WarehouseId,
    decimal Quantity,
    string MovementType,
    Guid? ReferenceId,
    Guid TenantId,
    DateTimeOffset OccurredOnUtc
) : IIntegrationEvent;
