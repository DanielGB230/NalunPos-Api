using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Application.Products.DTOs;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.Products.Queries;

/// <summary>
/// Query interna que transporta los parámetros de filtro y paginación al Handler.
/// </summary>
[HasPermission(Permissions.Products.View)]
public record GetProductsQuery(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    Guid? CategoryId = null,
    bool? IsActive = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null
) : IQuery<PagedResult<ProductDto>>;

public class GetProductsQueryHandler : IQueryHandler<GetProductsQuery, PagedResult<ProductDto>>
{
    private readonly IProductRepository _productRepository;

    public GetProductsQueryHandler(IProductRepository productRepository)
    {
        _productRepository = productRepository ?? throw new ArgumentNullException(nameof(productRepository));
    }

    public async Task<PagedResult<ProductDto>> HandleAsync(GetProductsQuery request, CancellationToken cancellationToken)
    {
        var filter = new ProductListFilter(
            request.PageNumber,
            request.PageSize,
            request.SearchTerm,
            request.CategoryId,
            request.IsActive,
            request.CreatedFrom,
            request.CreatedTo);

        var (items, totalCount) = await _productRepository.GetPagedAsync(filter, cancellationToken);

        var dtos = items.Select(ProductDto.FromEntity).ToList();

        return new PagedResult<ProductDto>(dtos, request.PageNumber, request.PageSize, totalCount);
    }
}
