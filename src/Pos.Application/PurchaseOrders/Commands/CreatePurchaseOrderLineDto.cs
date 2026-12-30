namespace Pos.Application.PurchaseOrders.Commands;

/// <summary>
/// Línea de entrada para crear una orden de compra.
/// </summary>
public record CreatePurchaseOrderLineDto(
    Guid ProductId,
    decimal Quantity,
    decimal UnitCostAmount,
    string Currency = "USD"
);
