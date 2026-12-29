namespace Pos.Api.Contracts.Requests;

public record GetPurchaseOrdersRequest : PaginationRequest
{
    /// <summary>Término de búsqueda por número de orden o nombre del proveedor (máximo 100 caracteres).</summary>
    public string? SearchTerm { get; init; }

    /// <summary>Estado exacto de la orden de compra.</summary>
    public Pos.Domain.Enums.PurchaseOrderStatus? Status { get; init; }

    /// <summary>Proveedor exacto de la orden.</summary>
    public Guid? SupplierId { get; init; }

    /// <summary>Almacén destino exacto de la orden.</summary>
    public Guid? WarehouseId { get; init; }

    /// <summary>
    /// Límite inferior inclusivo del rango de creación: <c>CreatedAtUtc &gt;= createdFrom</c>.
    /// Debe ser un instante UTC con offset explícito (por ejemplo, <c>2026-01-01T00:00:00Z</c>).
    /// </summary>
    public DateTime? CreatedFrom { get; init; }

    /// <summary>
    /// Límite superior EXCLUSIVO del rango de creación: <c>CreatedAtUtc &lt; createdTo</c>.
    /// Debe ser un instante UTC con offset explícito (por ejemplo, <c>2026-02-01T00:00:00Z</c>).
    /// Para un día local completo se envía el inicio del día siguiente.
    /// </summary>
    public DateTime? CreatedTo { get; init; }
}

public record CreatePurchaseOrderRequest(
    Guid SupplierId,
    Guid WarehouseId,
    string OrderNumber,
    List<CreatePurchaseOrderItemRequest> Items,
    string? Notes = null
);

public record CreatePurchaseOrderItemRequest(
    Guid ProductId,
    decimal Quantity,
    decimal UnitCostAmount,
    string Currency = "USD"
);

public record ReceivePurchaseOrderRequest(
    List<ReceivePurchaseOrderItemRequest> Lines
);

public record ReceivePurchaseOrderItemRequest(
    Guid ProductId,
    decimal ReceivedQuantity,
    string? BatchNumber = null,
    DateTime? ExpirationDate = null
);
