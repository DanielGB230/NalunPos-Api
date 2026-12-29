using Pos.Application.Common.Interfaces;
using Pos.Application.Suppliers.DTOs;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.Suppliers.Queries;

/// <summary>
/// Handler del resumen agregado de Proveedores.
/// Delega en una única consulta agrupada del repositorio. Sin caché.
/// </summary>
public class GetSuppliersSummaryQueryHandler : IQueryHandler<GetSuppliersSummaryQuery, SupplierSummaryDto>
{
    private readonly ISupplierRepository _supplierRepository;

    public GetSuppliersSummaryQueryHandler(ISupplierRepository supplierRepository)
    {
        _supplierRepository = supplierRepository ?? throw new ArgumentNullException(nameof(supplierRepository));
    }

    public async Task<SupplierSummaryDto> HandleAsync(
        GetSuppliersSummaryQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        SupplierSummary summary = await _supplierRepository.GetSummaryAsync(cancellationToken);

        return new SupplierSummaryDto(
            summary.Total,
            summary.Active,
            summary.Inactive);
    }
}
