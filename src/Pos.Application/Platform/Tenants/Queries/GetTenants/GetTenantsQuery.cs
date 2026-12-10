using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Platform.Tenants.DTOs;
using Pos.Domain.Interfaces;

namespace Pos.Application.Platform.Tenants.Queries.GetTenants;

/// <summary>
/// Query para obtener la lista paginada de Tenants registradas en la plataforma.
/// </summary>
[HasPermission(Permissions.Platform.Tenants.View)]
public record GetTenantsQuery(
    int PageNumber = 1,
    int PageSize = 10,
    string? SearchTerm = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null
) : IQuery<PagedResult<TenantDto>>;

/// <summary>
/// Handler de la consulta de Tenants paginada.
/// </summary>
public class GetTenantsQueryHandler : IQueryHandler<GetTenantsQuery, PagedResult<TenantDto>>
{
    private readonly ITenantRepository _tenantRepository;

    public GetTenantsQueryHandler(ITenantRepository tenantRepository)
    {
        _tenantRepository = tenantRepository ?? throw new ArgumentNullException(nameof(tenantRepository));
    }

    public async Task<PagedResult<TenantDto>> HandleAsync(GetTenantsQuery request, CancellationToken cancellationToken)
    {
        var (items, totalCount) = await _tenantRepository.GetPagedAsync(
            request.PageNumber,
            request.PageSize,
            request.SearchTerm,
            request.CreatedFrom,
            request.CreatedTo,
            cancellationToken);

        var dtos = items.Select(t => new TenantDto(
            t.Id,
            t.Name,
            t.TaxId.Value,
            t.Status,
            t.CreatedAtUtc
        )).ToList();

        return new PagedResult<TenantDto>(dtos, request.PageNumber, request.PageSize, totalCount);
    }
}
