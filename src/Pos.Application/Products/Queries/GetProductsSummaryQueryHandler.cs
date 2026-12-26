using Pos.Application.Common.Interfaces;
using Pos.Application.Products.DTOs;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.Products.Queries;

/// <summary>
/// Handler del resumen agregado de Productos.
/// Delega en una única consulta agrupada del repositorio. Sin caché.
/// </summary>
public class GetProductsSummaryQueryHandler : IQueryHandler<GetProductsSummaryQuery, ProductSummaryDto>
{
    private readonly IProductRepository _productRepository;

    public GetProductsSummaryQueryHandler(IProductRepository productRepository)
    {
        _productRepository = productRepository ?? throw new ArgumentNullException(nameof(productRepository));
    }

    public async Task<ProductSummaryDto> HandleAsync(
        GetProductsSummaryQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        ProductSummary summary = await _productRepository.GetSummaryAsync(cancellationToken);

        return new ProductSummaryDto(
            summary.Total,
            summary.Active,
            summary.Inactive);
    }
}
