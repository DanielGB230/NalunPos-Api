using Pos.Application.Common.Interfaces;
using Pos.Application.TenantSettings.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;

namespace Pos.Application.TenantSettings.Queries.GetTenantSettings;

/// <summary>
/// Handler de la configuración del tenant actual. Resuelve el tenant exclusivamente desde
/// <see cref="ICurrentTenantContext"/> y lee su moneda base inmutable.
/// </summary>
public class GetTenantSettingsQueryHandler : IQueryHandler<GetTenantSettingsQuery, Result<TenantSettingsDto>>
{
    private readonly ICurrentTenantContext _tenantContext;
    private readonly ITenantRepository _tenantRepository;

    public GetTenantSettingsQueryHandler(
        ICurrentTenantContext tenantContext,
        ITenantRepository tenantRepository)
    {
        _tenantContext = tenantContext ?? throw new ArgumentNullException(nameof(tenantContext));
        _tenantRepository = tenantRepository ?? throw new ArgumentNullException(nameof(tenantRepository));
    }

    public async Task<Result<TenantSettingsDto>> HandleAsync(
        GetTenantSettingsQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!_tenantContext.HasTenant ||
            !_tenantContext.TenantId.HasValue ||
            _tenantContext.TenantId.Value == PlatformScope.TenantId)
        {
            return Result.Fail<TenantSettingsDto>(DomainError.Validation(
                "tenant.required",
                "Se requiere un contexto de tenant activo para ejecutar esta operación."));
        }

        Guid tenantId = _tenantContext.RequireTenantId();
        Tenant? tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant is null)
        {
            return Result.Fail<TenantSettingsDto>(DomainError.NotFound(
                "Tenant.NotFound",
                "No se encontró el tenant del contexto actual."));
        }

        return Result.Ok(new TenantSettingsDto(tenant.BaseCurrency));
    }
}
