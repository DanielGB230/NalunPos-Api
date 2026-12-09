using Pos.Application.Common.Interfaces;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Interfaces;

namespace Pos.Application.Platform.Tenants.Queries.GetTenantById;

/// <summary>
/// Handler de la consulta de un Tenant por su identificador.
/// </summary>
public class GetTenantByIdQueryHandler : IQueryHandler<GetTenantByIdQuery, Result<TenantDto>>
{
    private readonly ITenantRepository _tenantRepository;

    public GetTenantByIdQueryHandler(ITenantRepository tenantRepository)
    {
        _tenantRepository = tenantRepository ?? throw new ArgumentNullException(nameof(tenantRepository));
    }

    public async Task<Result<TenantDto>> HandleAsync(GetTenantByIdQuery request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var t = await _tenantRepository.GetByIdAsync(request.Id, cancellationToken);
        if (t is null)
        {
            return Result.Fail<TenantDto>(DomainError.NotFound(
                "Tenant.NotFound",
                $"No se encontró el tenant con el ID '{request.Id}'."));
        }

        return Result.Ok(new TenantDto(
            t.Id,
            t.Name,
            t.TaxId.Value,
            t.Status,
            t.CreatedAtUtc));
    }
}
