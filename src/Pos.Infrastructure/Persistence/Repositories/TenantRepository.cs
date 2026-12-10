using Microsoft.EntityFrameworkCore;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Repositories;

public class TenantRepository : ITenantRepository
{
    private readonly PosDbContext _context;

    public TenantRepository(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Tenants.FirstOrDefaultAsync(t => t.Id == id, cancellationToken);
    }

    public async Task<bool> ExistsByTaxIdAsync(string taxId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(taxId)) return false;
        var taxIdVo = new Pos.Domain.ValueObjects.CompanyTaxId(taxId.Trim());
        return await _context.Tenants.AnyAsync(t => t.TaxId == taxIdVo, cancellationToken);
    }

    public async Task AddAsync(Tenant tenant, CancellationToken cancellationToken = default)
    {
        await _context.Tenants.AddAsync(tenant, cancellationToken);
    }

    public void Update(Tenant tenant)
    {
        _context.Tenants.Update(tenant);
    }

    public async Task<(IReadOnlyList<Tenant> Items, int TotalCount)> GetPagedAsync(
        TenantListFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = _context.Tenants
            .AsNoTracking();

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            // LIKE con comodines literales: % y _ se escapan para que la búsqueda no
            // interprete caracteres del usuario como comodines de SQL Server.
            string pattern = $"%{EscapeLikePattern(filter.SearchTerm.Trim())}%";
            query = query.Where(t =>
                EF.Functions.Like(t.Name, pattern, "\\") ||
                EF.Functions.Like(t.TaxId, pattern, "\\"));
        }

        if (filter.Status.HasValue)
        {
            query = query.Where(t => t.Status == filter.Status.Value);
        }

        // createdFrom es inclusivo: CreatedAtUtc >= createdFrom.
        if (filter.CreatedFrom.HasValue)
        {
            query = query.Where(t => t.CreatedAtUtc >= filter.CreatedFrom.Value);
        }

        // createdTo es EXCLUSIVO: CreatedAtUtc < createdTo. Con un rango [from, to) un tenant
        // creado exactamente en el límite superior nunca aparece en el intervalo.
        if (filter.CreatedTo.HasValue)
        {
            query = query.Where(t => t.CreatedAtUtc < filter.CreatedTo.Value);
        }

        var totalCount = await query.CountAsync(cancellationToken);

        // Todos los órdenes desempatan por Id: la paginación es estable aunque varias
        // filas compartan fecha de creación o nombre.
        IOrderedQueryable<Tenant> ordered = filter.Sort switch
        {
            TenantListSort.CreatedAsc => query
                .OrderBy(t => t.CreatedAtUtc)
                .ThenBy(t => t.Id),
            TenantListSort.NameAsc => query
                .OrderBy(t => t.Name)
                .ThenBy(t => t.Id),
            _ => query
                .OrderByDescending(t => t.CreatedAtUtc)
                .ThenBy(t => t.Id)
        };

        var items = await ordered
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task<TenantSummary> GetSummaryAsync(
        DateTime monthStartUtc,
        DateTime nextMonthStartUtc,
        CancellationToken cancellationToken = default)
    {
        // UNA sola consulta agrupada: los cinco contadores salen del mismo barrido.
        var summary = await _context.Tenants
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Active = group.Count(t => t.Status == TenantStatus.Active),
                PendingProvisioning = group.Count(t => t.Status == TenantStatus.PendingProvisioning),
                Suspended = group.Count(t => t.Status == TenantStatus.Suspended),
                CreatedThisMonth = group.Count(t =>
                    t.CreatedAtUtc >= monthStartUtc && t.CreatedAtUtc < nextMonthStartUtc)
            })
            .SingleOrDefaultAsync(cancellationToken);

        return summary is null
            ? new TenantSummary(0, 0, 0, 0, 0)
            : new TenantSummary(
                summary.Total,
                summary.Active,
                summary.PendingProvisioning,
                summary.Suspended,
                summary.CreatedThisMonth);
    }

    /// <summary>
    /// Escapa los caracteres especiales de <c>LIKE</c> de SQL Server usando <c>\</c>
    /// como carácter de escape: <c>%</c>, <c>_</c> y <c>[</c> se tratan literalmente.
    /// </summary>
    private static string EscapeLikePattern(string value)
    {
        return value
            .Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("%", "\\%", StringComparison.Ordinal)
            .Replace("_", "\\_", StringComparison.Ordinal)
            .Replace("[", "\\[", StringComparison.Ordinal);
    }
}
