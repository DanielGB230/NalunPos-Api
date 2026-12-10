using Pos.Application.Common.Interfaces;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.Platform.Tenants.Queries.GetTenantsSummary;

/// <summary>
/// Handler del resumen agregado de Tenants.
/// Calcula el mes UTC en curso con <see cref="TimeProvider"/> y delega en una única
/// consulta agrupada del repositorio. Sin caché.
/// </summary>
public class GetTenantsSummaryQueryHandler : IQueryHandler<GetTenantsSummaryQuery, TenantSummaryDto>
{
    private readonly ITenantRepository _tenantRepository;
    private readonly TimeProvider _timeProvider;

    public GetTenantsSummaryQueryHandler(
        ITenantRepository tenantRepository,
        TimeProvider timeProvider)
    {
        _tenantRepository = tenantRepository ?? throw new ArgumentNullException(nameof(tenantRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<TenantSummaryDto> HandleAsync(
        GetTenantsSummaryQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        DateTime monthStartUtc = new(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime nextMonthStartUtc = monthStartUtc.AddMonths(1);

        TenantSummary summary = await _tenantRepository.GetSummaryAsync(
            monthStartUtc,
            nextMonthStartUtc,
            cancellationToken);

        return new TenantSummaryDto(
            summary.Total,
            summary.Active,
            summary.PendingProvisioning,
            summary.Suspended,
            summary.CreatedThisMonth);
    }
}
