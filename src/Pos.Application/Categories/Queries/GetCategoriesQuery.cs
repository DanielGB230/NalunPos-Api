using Pos.Application.Categories.DTOs;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Common.Models;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.Categories.Queries;

/// <summary>
/// Query interna que transporta los parámetros de filtro y paginación al Handler.
/// </summary>
[HasPermission(Permissions.Categories.View)]
public record GetCategoriesQuery(
    int PageNumber = 1,
    int PageSize = 20,
    string? SearchTerm = null,
    bool? IsActive = null,
    DateTime? CreatedFrom = null,
    DateTime? CreatedTo = null
) : IQuery<PagedResult<CategoryDto>>;

public class GetCategoriesQueryHandler : IQueryHandler<GetCategoriesQuery, PagedResult<CategoryDto>>
{
    private readonly ICategoryRepository _categoryRepository;

    public GetCategoriesQueryHandler(ICategoryRepository categoryRepository)
    {
        _categoryRepository = categoryRepository ?? throw new ArgumentNullException(nameof(categoryRepository));
    }

    public async Task<PagedResult<CategoryDto>> HandleAsync(GetCategoriesQuery request, CancellationToken cancellationToken)
    {
        var filter = new CategoryListFilter(
            request.PageNumber,
            request.PageSize,
            request.SearchTerm,
            request.IsActive,
            request.CreatedFrom,
            request.CreatedTo);

        var (items, totalCount) = await _categoryRepository.GetPagedAsync(filter, cancellationToken);

        var dtos = items.Select(CategoryDto.FromEntity).ToList();

        return new PagedResult<CategoryDto>(dtos, request.PageNumber, request.PageSize, totalCount);
    }
}
