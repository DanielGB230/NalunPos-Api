using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.PurchaseOrders.DTOs;

namespace Pos.Application.PurchaseOrders.Queries;

/// <summary>
/// Query del resumen agregado de Órdenes de Compra del tenant actual.
/// Comparte el permiso de lectura del listado y no tiene parámetros de entrada.
/// </summary>
[RequiresTenant]
[HasPermission(Permissions.PurchaseOrders.View)]
public record GetPurchaseOrdersSummaryQuery : IQuery<PurchaseOrderSummaryDto>;
