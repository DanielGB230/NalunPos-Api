using Pos.Application.Categories.DTOs;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

namespace Pos.Application.Categories.Queries;

/// <summary>
/// Handler del resumen agregado de Categorías.
/// Calcula el mes UTC en curso con <see cref="TimeProvider"/> y delega en una única
/// consulta agrupada del repositorio. Sin caché.
/// </summary>
public class GetCategoriesSummaryQueryHandler : IQueryHandler<GetCategoriesSummaryQuery, CategorySummaryDto>
{
    private readonly ICategoryRepository _categoryRepository;
    private readonly TimeProvider _timeProvider;

    public GetCategoriesSummaryQueryHandler(
        ICategoryRepository categoryRepository,
        TimeProvider timeProvider)
    {
        _categoryRepository = categoryRepository ?? throw new ArgumentNullException(nameof(categoryRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<CategorySummaryDto> HandleAsync(
        GetCategoriesSummaryQuery request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        DateTime nowUtc = _timeProvider.GetUtcNow().UtcDateTime;
        DateTime monthStartUtc = new(nowUtc.Year, nowUtc.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        DateTime nextMonthStartUtc = monthStartUtc.AddMonths(1);

        CategorySummary summary = await _categoryRepository.GetSummaryAsync(
            monthStartUtc,
            nextMonthStartUtc,
            cancellationToken);

        return new CategorySummaryDto(
            summary.Total,
            summary.Active,
            summary.Inactive,
            summary.CreatedThisMonth);
    }
}
