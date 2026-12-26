using Microsoft.EntityFrameworkCore;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Repositories;

public class ProductRepository : IProductRepository
{
    private readonly PosDbContext _context;

    public ProductRepository(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<Product?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Products.FirstOrDefaultAsync(p => p.Id == id, cancellationToken);
    }

    public async Task<Product?> GetBySkuAsync(Sku sku, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sku);
        return await _context.Products.AsNoTracking().FirstOrDefaultAsync(p => p.Sku.Value == sku.Value, cancellationToken);
    }

    public async Task<(IReadOnlyList<Product> Items, int TotalCount)> GetPagedAsync(
        ProductListFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = _context.Products.AsNoTracking().AsQueryable();

        if (filter.IsActive.HasValue)
        {
            query = query.Where(p => p.IsActive == filter.IsActive.Value);
        }

        if (filter.CategoryId.HasValue && filter.CategoryId.Value != Guid.Empty)
        {
            query = query.Where(p => p.CategoryId == filter.CategoryId.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            string pattern = $"%{SqlLikePattern.Escape(filter.SearchTerm.Trim())}%";
            query = query.Where(p =>
                EF.Functions.Like(p.Name, pattern, "\\") ||
                EF.Functions.Like(p.Sku.Value, pattern, "\\") ||
                (p.Description != null && EF.Functions.Like(p.Description, pattern, "\\")) ||
                (p.Brand != null && EF.Functions.Like(p.Brand, pattern, "\\")));
        }

        // createdFrom es inclusivo: CreatedAtUtc >= createdFrom.
        if (filter.CreatedFrom.HasValue)
        {
            query = query.Where(p => p.CreatedAtUtc >= filter.CreatedFrom.Value);
        }

        // createdTo es EXCLUSIVO: CreatedAtUtc < createdTo. Con un rango [from, to) un
        // producto creado exactamente en el límite superior nunca aparece en el intervalo.
        if (filter.CreatedTo.HasValue)
        {
            query = query.Where(p => p.CreatedAtUtc < filter.CreatedTo.Value);
        }

        int totalCount = await query.CountAsync(cancellationToken);

        // El orden desempata por Id: la paginación es estable aunque dos filas compartan nombre
        // bajo la colación vigente de SQL Server.
        var items = await query
            .OrderBy(p => p.Name)
            .ThenBy(p => p.Id)
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task<ProductSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        // UNA sola consulta agrupada: los tres contadores salen del mismo barrido.
        var summary = await _context.Products
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Active = group.Count(p => p.IsActive),
                Inactive = group.Count(p => !p.IsActive)
            })
            .SingleOrDefaultAsync(cancellationToken);

        return summary is null
            ? new ProductSummary(0, 0, 0)
            : new ProductSummary(
                summary.Total,
                summary.Active,
                summary.Inactive);
    }

    public async Task<bool> ExistsBySkuAsync(Sku sku, Guid? excludeId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(sku);
        return await _context.Products.AnyAsync(p => p.Sku.Value == sku.Value && (excludeId == null || p.Id != excludeId.Value), cancellationToken);
    }

    public async Task AddAsync(Product product, CancellationToken cancellationToken = default)
    {
        await _context.Products.AddAsync(product, cancellationToken);
    }

    public void Update(Product product)
    {
        _context.Products.Update(product);
    }

    public void Delete(Product product)
    {
        _context.Products.Remove(product);
    }
}
