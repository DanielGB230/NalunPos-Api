namespace Pos.Application.PurchaseOrders.Commands;

/// <summary>
/// Línea de entrada para registrar la recepción de mercadería de una orden de compra.
/// </summary>
public record ReceivePurchaseOrderLineDto(
    Guid ProductId,
    decimal ReceivedQuantity,
    string? BatchNumber = null,
    DateTime? ExpirationDate = null
);
