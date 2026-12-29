using Microsoft.EntityFrameworkCore;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;
using Pos.Domain.ValueObjects;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Repositories;

public class SupplierRepository : ISupplierRepository
{
    private readonly PosDbContext _context;

    public SupplierRepository(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<Supplier?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Suppliers.FirstOrDefaultAsync(s => s.Id == id, cancellationToken);
    }

    public async Task<Supplier?> GetByTaxIdAsync(TaxId taxId, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taxId);
        return await _context.Suppliers.FirstOrDefaultAsync(s => s.TaxId.Value == taxId.Value, cancellationToken);
    }

    public async Task<(IReadOnlyList<Supplier> Items, int TotalCount)> GetPagedAsync(
        SupplierListFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = _context.Suppliers.AsNoTracking().AsQueryable();

        if (filter.IsActive.HasValue)
        {
            query = query.Where(s => s.IsActive == filter.IsActive.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            // LIKE con comodines literales: % y _ (y [) se escapan para que la búsqueda no
            // interprete caracteres del usuario como comodines de SQL Server.
            string pattern = $"%{SqlLikePattern.Escape(filter.SearchTerm.Trim())}%";
            query = query.Where(s =>
                EF.Functions.Like(s.Name, pattern, "\\") ||
                EF.Functions.Like(s.TaxId.Value, pattern, "\\") ||
                EF.Functions.Like(s.ContactName, pattern, "\\") ||
                EF.Functions.Like(s.Email, pattern, "\\"));
        }

        int totalCount = await query.CountAsync(cancellationToken);

        // El orden desempata por Id: la paginación es estable aunque dos filas compartan nombre
        // bajo la colación vigente de SQL Server.
        var items = await query
            .OrderBy(s => s.Name)
            .ThenBy(s => s.Id)
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task<SupplierSummary> GetSummaryAsync(CancellationToken cancellationToken = default)
    {
        // UNA sola consulta agrupada: los tres contadores salen del mismo barrido.
        var summary = await _context.Suppliers
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Active = group.Count(s => s.IsActive),
                Inactive = group.Count(s => !s.IsActive)
            })
            .SingleOrDefaultAsync(cancellationToken);

        return summary is null
            ? new SupplierSummary(0, 0, 0)
            : new SupplierSummary(
                summary.Total,
                summary.Active,
                summary.Inactive);
    }

    public async Task<bool> ExistsByTaxIdAsync(TaxId taxId, Guid? excludeId = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(taxId);
        return await _context.Suppliers.AnyAsync(s => s.TaxId.Value == taxId.Value && (excludeId == null || s.Id != excludeId.Value), cancellationToken);
    }

    public async Task AddAsync(Supplier supplier, CancellationToken cancellationToken = default)
    {
        await _context.Suppliers.AddAsync(supplier, cancellationToken);
    }

    public void Update(Supplier supplier)
    {
        _context.Suppliers.Update(supplier);
    }

    public void Delete(Supplier supplier)
    {
        _context.Suppliers.Remove(supplier);
    }
}
