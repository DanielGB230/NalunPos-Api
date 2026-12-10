using Pos.Domain.Entities;
using Pos.Domain.Models;

namespace Pos.Domain.Interfaces;

/// <summary>
/// Contrato del repositorio de Tenants (Agregado de Dominio).
/// </summary>
public interface ITenantRepository
{
    Task<Tenant?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<bool> ExistsByTaxIdAsync(string taxId, CancellationToken cancellationToken = default);
    Task AddAsync(Tenant tenant, CancellationToken cancellationToken = default);
    void Update(Tenant tenant);
    Task<(IReadOnlyList<Tenant> Items, int TotalCount)> GetPagedAsync(
        TenantListFilter filter,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene los contadores agregados de Tenants en una sola consulta.
    /// </summary>
    /// <param name="monthStartUtc">Inicio del mes UTC en curso (inclusivo).</param>
    /// <param name="nextMonthStartUtc">Inicio del mes UTC siguiente (EXCLUSIVO).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task<TenantSummary> GetSummaryAsync(
        DateTime monthStartUtc,
        DateTime nextMonthStartUtc,
        CancellationToken cancellationToken = default);
}
