using Microsoft.EntityFrameworkCore;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Repositories;

public class StockLevelRepository : IStockLevelRepository
{
    private readonly PosDbContext _context;

    public StockLevelRepository(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task AddAsync(StockLevel stockLevel, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(stockLevel);
        await _context.StockLevels.AddAsync(stockLevel, cancellationToken);
    }

    public async Task<StockLevel?> GetAsync(
        Guid productId,
        Guid warehouseId,
        Guid? containerId = null,
        CancellationToken cancellationToken = default)
    {
        return await _context.StockLevels
            .FirstOrDefaultAsync(s =>
                s.ProductId == productId &&
                s.WarehouseId == warehouseId &&
                s.ContainerId == containerId,
                cancellationToken);
    }

    public async Task<IReadOnlyList<StockLevel>> GetByWarehouseAsync(Guid warehouseId, CancellationToken cancellationToken = default)
    {
        return await _context.StockLevels
            .Where(s => s.WarehouseId == warehouseId)
            .AsNoTracking()
            .ToListAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<(StockLevel StockLevel, Product Product, Warehouse Warehouse)> Items, int TotalCount)>
        GetDetailedPagedAsync(
            Guid? warehouseId,
            string? searchTerm,
            bool lowStockOnly,
            int pageNumber,
            int pageSize,
            CancellationToken cancellationToken = default)
    {
        var query = from stockLevel in _context.StockLevels.AsNoTracking()
                    join product in _context.Products.AsNoTracking()
                        on stockLevel.ProductId equals product.Id
                    join warehouse in _context.Warehouses.AsNoTracking()
                        on stockLevel.WarehouseId equals warehouse.Id
                    select new { stockLevel, product, warehouse };

        if (warehouseId.HasValue && warehouseId.Value != Guid.Empty)
        {
            query = query.Where(item => item.stockLevel.WarehouseId == warehouseId.Value);
        }

        if (!string.IsNullOrWhiteSpace(searchTerm))
        {
            string term = searchTerm.Trim();
            string pattern = $"%{SqlLikePattern.Escape(term)}%";
            Barcode? exactBarcode = term.Length is >= 5 and <= 50 ? Barcode.Create(term) : null;

            query = query.Where(item =>
                EF.Functions.Like(item.product.Name, pattern, "\\") ||
                EF.Functions.Like(item.product.Sku.Value, pattern, "\\") ||
                (exactBarcode != null && item.product.Barcode == exactBarcode));
        }

        if (lowStockOnly)
        {
            query = query.Where(item => item.stockLevel.QuantityAvailable <= item.stockLevel.MinStockThreshold);
        }

        int totalCount = await query.CountAsync(cancellationToken);
        var items = await query
            .OrderBy(item => item.product.Name)
            .ThenBy(item => item.stockLevel.Id)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToListAsync(cancellationToken);

        return (items.Select(item => (item.stockLevel, item.product, item.warehouse)).ToList(), totalCount);
    }

    public async Task<StockLevel?> GetByIdAsync(
        Guid stockLevelId,
        CancellationToken cancellationToken = default)
    {
        return await _context.StockLevels
            .FirstOrDefaultAsync(stockLevel => stockLevel.Id == stockLevelId, cancellationToken);
    }

    public async Task<IReadOnlyList<StockLevel>> GetBelowThresholdAsync(Guid? warehouseId, CancellationToken cancellationToken = default)
    {
        var query = _context.StockLevels
            .Where(s => s.QuantityAvailable <= s.MinStockThreshold)
            .AsNoTracking();

        if (warehouseId.HasValue && warehouseId.Value != Guid.Empty)
        {
            query = query.Where(s => s.WarehouseId == warehouseId.Value);
        }

        return await query.ToListAsync(cancellationToken);
    }

    public void Update(StockLevel stockLevel)
    {
        ArgumentNullException.ThrowIfNull(stockLevel);
        _context.StockLevels.Update(stockLevel);
    }
}