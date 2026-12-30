namespace Pos.Application.Tests.Support.Fakes;

using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

public sealed class FakePurchaseOrderRepository : IPurchaseOrderRepository
{
    /// <summary>Colección en memoria de órdenes de compra.</summary>
    public List<PurchaseOrder> Orders { get; } = [];

    public Task<PurchaseOrder?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Orders.FirstOrDefault(o => o.Id == id));

    public Task<PurchaseOrderListEntry?> GetEntryByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var order = Orders.FirstOrDefault(o => o.Id == id);
        return Task.FromResult(order is null
            ? null
            : new PurchaseOrderListEntry(order, string.Empty, string.Empty));
    }

    public Task<PurchaseOrder?> GetByOrderNumberAsync(string orderNumber, CancellationToken cancellationToken = default) => Task.FromResult(Orders.FirstOrDefault(o => o.OrderNumber == orderNumber));

    public Task AddAsync(PurchaseOrder order, CancellationToken cancellationToken = default)
    {
        Orders.Add(order);
        return Task.CompletedTask;
    }

    public void Update(PurchaseOrder order)
    {
    }

    public Task<(IReadOnlyList<PurchaseOrderListEntry> Items, int TotalCount)> GetPagedAsync(
        PurchaseOrderListFilter filter,
        CancellationToken cancellationToken = default)
    {
        var filtered = Orders
            .Where(o => (!filter.Status.HasValue || o.Status == filter.Status.Value)
                     && (!filter.SupplierId.HasValue || filter.SupplierId.Value == Guid.Empty || o.SupplierId == filter.SupplierId.Value)
                     && (!filter.WarehouseId.HasValue || filter.WarehouseId.Value == Guid.Empty || o.WarehouseId == filter.WarehouseId.Value)
                     && (!filter.CreatedFrom.HasValue || o.CreatedAtUtc >= filter.CreatedFrom.Value)
                     && (!filter.CreatedTo.HasValue || o.CreatedAtUtc < filter.CreatedTo.Value))
            .OrderByDescending(o => o.CreatedAtUtc)
            .ThenBy(o => o.Id)
            .ToList();

        var items = filtered
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .Select(o => new PurchaseOrderListEntry(o, string.Empty, string.Empty))
            .ToList();

        return Task.FromResult<(IReadOnlyList<PurchaseOrderListEntry>, int)>((items, filtered.Count));
    }

    public Task<PurchaseOrderSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        int total = Orders.Count;
        return Task.FromResult(new PurchaseOrderSummary(
            total,
            Orders.Count(o => o.Status == PurchaseOrderStatus.Draft),
            Orders.Count(o => o.Status == PurchaseOrderStatus.Sent),
            Orders.Count(o => o.Status == PurchaseOrderStatus.PartiallyReceived),
            Orders.Count(o => o.Status == PurchaseOrderStatus.Received),
            Orders.Count(o => o.Status == PurchaseOrderStatus.Cancelled)));
    }
}
