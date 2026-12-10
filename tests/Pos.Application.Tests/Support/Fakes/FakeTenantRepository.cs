namespace Pos.Application.Tests.Support.Fakes;

using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

public sealed class FakeTenantRepository : ITenantRepository
{
    /// <summary>Colección en memoria de inquilinos (tenants).</summary>
    public List<Tenant> Tenants { get; } = [];

    public Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return Task.FromResult(Tenants.FirstOrDefault(t => t.Id == id));
    }

    public Task<bool> ExistsByTaxIdAsync(string taxId, CancellationToken cancellationToken = default)
    {
        string normalized = taxId.Trim();
        return Task.FromResult(Tenants.Any(t => t.TaxId.Value.Equals(normalized, StringComparison.OrdinalIgnoreCase)));
    }

    public Task AddAsync(Tenant tenant, CancellationToken cancellationToken = default)
    {
        Tenants.Add(tenant);
        return Task.CompletedTask;
    }

    public void Update(Tenant tenant)
    {
    }

    public Task<(IReadOnlyList<Tenant> Items, int TotalCount)> GetPagedAsync(
        TenantListFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        IEnumerable<Tenant> query = Tenants;

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            query = query.Where(t =>
                t.Name.Contains(filter.SearchTerm, StringComparison.OrdinalIgnoreCase) ||
                t.TaxId.Value.Contains(filter.SearchTerm, StringComparison.OrdinalIgnoreCase));
        }

        if (filter.Status.HasValue)
        {
            query = query.Where(t => t.Status == filter.Status.Value);
        }

        // Misma semántica que el repositorio real: [createdFrom, createdTo).
        if (filter.CreatedFrom.HasValue)
        {
            query = query.Where(t => t.CreatedAtUtc >= filter.CreatedFrom.Value);
        }

        if (filter.CreatedTo.HasValue)
        {
            query = query.Where(t => t.CreatedAtUtc < filter.CreatedTo.Value);
        }

        IOrderedEnumerable<Tenant> ordered = filter.Sort switch
        {
            TenantListSort.CreatedAsc => query
                .OrderBy(t => t.CreatedAtUtc)
                .ThenBy(t => t.Id),
            TenantListSort.NameAsc => query
                .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(t => t.Id),
            _ => query
                .OrderByDescending(t => t.CreatedAtUtc)
                .ThenBy(t => t.Id)
        };

        var list = ordered
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToList();

        return Task.FromResult<(IReadOnlyList<Tenant>, int)>((list, query.Count()));
    }

    public Task<TenantSummary> GetSummaryAsync(
        DateTime monthStartUtc,
        DateTime nextMonthStartUtc,
        CancellationToken cancellationToken = default)
    {
        var summary = new TenantSummary(
            Tenants.Count,
            Tenants.Count(t => t.Status == TenantStatus.Active),
            Tenants.Count(t => t.Status == TenantStatus.PendingProvisioning),
            Tenants.Count(t => t.Status == TenantStatus.Suspended),
            Tenants.Count(t =>
                t.CreatedAtUtc >= monthStartUtc && t.CreatedAtUtc < nextMonthStartUtc));

        return Task.FromResult(summary);
    }
}
