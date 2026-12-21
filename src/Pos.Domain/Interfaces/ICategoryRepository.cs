using Pos.Domain.Entities;
using Pos.Domain.Models;

namespace Pos.Domain.Interfaces;

public interface ICategoryRepository
{
    Task<Category?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default);
    Task<Category?> GetByNameAsync(string name, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Category>> GetAllAsync(CancellationToken cancellationToken = default);
    Task<(IReadOnlyList<Category> Items, int TotalCount)> GetPagedAsync(
        CategoryListFilter filter,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene los contadores agregados de Categorías del tenant actual en una sola consulta.
    /// </summary>
    /// <param name="monthStartUtc">Inicio del mes UTC en curso (inclusivo).</param>
    /// <param name="nextMonthStartUtc">Inicio del mes UTC siguiente (EXCLUSIVO).</param>
    /// <param name="cancellationToken">Token de cancelación.</param>
    Task<CategorySummary> GetSummaryAsync(
        DateTime monthStartUtc,
        DateTime nextMonthStartUtc,
        CancellationToken cancellationToken = default);

    Task<bool> ExistsByNameAsync(string name, Guid? excludeId = null, CancellationToken cancellationToken = default);
    Task AddAsync(Category category, CancellationToken cancellationToken = default);
    void Update(Category category);
    void Delete(Category category);
}
