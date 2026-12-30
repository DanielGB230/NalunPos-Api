using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.PurchaseOrders.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Enums;

namespace Pos.Application.PurchaseOrders.Queries;

/// <summary>
/// Query interna que transporta los parámetros de filtro y paginación al Handler.
/// Devuelve un <see cref="Result{T}"/> con <see cref="PagedResult{T}"/> para conservar el
/// contrato JSON declarado por el endpoint y propagar errores de validación estables.
/// </summary>
[RequiresTenant]
[HasPermission(Permissions.PurchaseOrders.View)]
public record GetPurchaseOrdersQuery(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    PurchaseOrderStatus? Status = null,
    Guid? SupplierId = null,
    Guid? WarehouseId = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null
) : IQuery<Result<PagedResult<PurchaseOrderDto>>>;
