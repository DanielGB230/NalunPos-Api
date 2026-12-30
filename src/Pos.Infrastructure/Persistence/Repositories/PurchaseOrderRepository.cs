using Microsoft.EntityFrameworkCore;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Repositories;

public class PurchaseOrderRepository : IPurchaseOrderRepository
{
    private readonly PosDbContext _context;

    public PurchaseOrderRepository(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task AddAsync(PurchaseOrder order, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(order);
        await _context.PurchaseOrders.AddAsync(order, cancellationToken);
    }

    public async Task<PurchaseOrder?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.PurchaseOrders
            .Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
    }

    public async Task<PurchaseOrderListEntry?> GetEntryByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        // Una sola lectura del repositorio: nombres de proveedor/almacén vía JOIN + líneas
        // en lote. La orden guardada debe ser legible; si no, se devuelve null explícito
        // para que el caso de uso falle en vez de responder con textos vacíos.
        var names = await (
                from p in _context.PurchaseOrders.AsNoTracking()
                join s in _context.Suppliers.AsNoTracking() on p.SupplierId equals s.Id
                join w in _context.Warehouses.AsNoTracking() on p.WarehouseId equals w.Id
                where p.Id == id
                select new
                {
                    SupplierName = s.Name,
                    WarehouseName = w.Name
                })
            .FirstOrDefaultAsync(cancellationToken);

        if (names is null)
        {
            return null;
        }

        var order = await _context.PurchaseOrders
            .AsNoTracking()
            .Include(p => p.Lines)
            .FirstOrDefaultAsync(p => p.Id == id, cancellationToken);

        return order is null
            ? null
            : new PurchaseOrderListEntry(order, names.SupplierName, names.WarehouseName);
    }

    public async Task<(IReadOnlyList<PurchaseOrderListEntry> Items, int TotalCount)> GetPagedAsync(
        PurchaseOrderListFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = _context.PurchaseOrders
            .AsNoTracking()
            .AsQueryable();

        if (filter.Status.HasValue)
        {
            query = query.Where(p => p.Status == filter.Status.Value);
        }

        if (filter.SupplierId.HasValue && filter.SupplierId.Value != Guid.Empty)
        {
            query = query.Where(p => p.SupplierId == filter.SupplierId.Value);
        }

        if (filter.WarehouseId.HasValue && filter.WarehouseId.Value != Guid.Empty)
        {
            query = query.Where(p => p.WarehouseId == filter.WarehouseId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            // LIKE con comodines literales: % y _ (y [) se escapan para que la búsqueda no
            // interprete caracteres del usuario como comodines de SQL Server.
            string pattern = $"%{SqlLikePattern.Escape(filter.SearchTerm.Trim())}%";
            query = query.Where(p =>
                EF.Functions.Like(p.OrderNumber, pattern, "\\") ||
                _context.Suppliers.Any(s =>
                    s.Id == p.SupplierId &&
                    EF.Functions.Like(s.Name, pattern, "\\")));
        }

        // createdFrom es inclusivo: CreatedAtUtc >= createdFrom.
        if (filter.CreatedFrom.HasValue)
        {
            query = query.Where(p => p.CreatedAtUtc >= filter.CreatedFrom.Value);
        }

        // createdTo es EXCLUSIVO: CreatedAtUtc < createdTo. Con un rango [from, to) una
        // orden creada exactamente en el límite superior nunca aparece en el intervalo.
        if (filter.CreatedTo.HasValue)
        {
            query = query.Where(p => p.CreatedAtUtc < filter.CreatedTo.Value);
        }

        int totalCount = await query.CountAsync(cancellationToken);

        if (totalCount == 0)
        {
            return ([], 0);
        }

        // Página actual con orden determinista (CreatedAtUtc desc, Id): los nombres de
        // proveedor y almacén se resuelven con JOIN en la misma consulta, sin N+1.
        var pageRows = await (
                from p in query
                join s in _context.Suppliers.AsNoTracking() on p.SupplierId equals s.Id
                join w in _context.Warehouses.AsNoTracking() on p.WarehouseId equals w.Id
                orderby p.CreatedAtUtc descending, p.Id
                select new
                {
                    p.Id,
                    SupplierName = s.Name,
                    WarehouseName = w.Name
                })
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        if (pageRows.Count == 0)
        {
            return ([], totalCount);
        }

        List<Guid> pageIds = pageRows.Select(row => row.Id).ToList();
        var orders = await _context.PurchaseOrders
            .AsNoTracking()
            .Include(p => p.Lines)
            .Where(p => pageIds.Contains(p.Id))
            .ToListAsync(cancellationToken);

        var ordersById = orders.ToDictionary(order => order.Id);
        var items = new List<PurchaseOrderListEntry>(pageRows.Count);

        foreach (var row in pageRows)
        {
            if (ordersById.TryGetValue(row.Id, out PurchaseOrder? order))
            {
                items.Add(new PurchaseOrderListEntry(order, row.SupplierName, row.WarehouseName));
            }
        }

        return (items, totalCount);
    }

    public async Task<PurchaseOrderSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        // UNA sola consulta agrupada: los seis contadores salen del mismo barrido.
        var summary = await _context.PurchaseOrders
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Draft = group.Count(p => p.Status == PurchaseOrderStatus.Draft),
                Sent = group.Count(p => p.Status == PurchaseOrderStatus.Sent),
                PartiallyReceived = group.Count(p => p.Status == PurchaseOrderStatus.PartiallyReceived),
                Received = group.Count(p => p.Status == PurchaseOrderStatus.Received),
                Cancelled = group.Count(p => p.Status == PurchaseOrderStatus.Cancelled)
            })
            .SingleOrDefaultAsync(cancellationToken);

        return summary is null
            ? new PurchaseOrderSummary(0, 0, 0, 0, 0, 0)
            : new PurchaseOrderSummary(
                summary.Total,
                summary.Draft,
                summary.Sent,
                summary.PartiallyReceived,
                summary.Received,
                summary.Cancelled);
    }

    public void Update(PurchaseOrder order)
    {
        ArgumentNullException.ThrowIfNull(order);
        _context.PurchaseOrders.Update(order);
    }
}
