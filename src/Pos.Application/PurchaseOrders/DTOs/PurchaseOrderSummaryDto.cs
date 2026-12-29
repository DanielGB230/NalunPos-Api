namespace Pos.Application.PurchaseOrders.DTOs;

/// <summary>
/// Contadores agregados de Órdenes de Compra del tenant actual calculados en una sola
/// consulta agrupada por estado.
/// </summary>
/// <param name="Total">Total de órdenes de compra del tenant actual.</param>
/// <param name="Draft">Órdenes en estado <c>Draft</c>.</param>
/// <param name="Sent">Órdenes en estado <c>Sent</c>.</param>
/// <param name="PartiallyReceived">Órdenes en estado <c>PartiallyReceived</c>.</param>
/// <param name="Received">Órdenes en estado <c>Received</c>.</param>
/// <param name="Cancelled">Órdenes en estado <c>Cancelled</c>.</param>
public sealed record PurchaseOrderSummaryDto(
    int Total,
    int Draft,
    int Sent,
    int PartiallyReceived,
    int Received,
    int Cancelled);
