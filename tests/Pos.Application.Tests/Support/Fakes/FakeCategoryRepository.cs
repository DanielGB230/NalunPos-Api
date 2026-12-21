namespace Pos.Application.Tests.Support.Fakes;

using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;

public sealed class FakeCategoryRepository : ICategoryRepository
{
    /// <summary>Colección en memoria de categorías.</summary>
    public List<Category> Categories { get; } = [];
    public Task<Category?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default) => Task.FromResult(Categories.FirstOrDefault(c => c.Id == id));
    public Task<Category?> GetByNameAsync(string name, CancellationToken cancellationToken = default) => Task.FromResult(Categories.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase)));
    public Task<IReadOnlyList<Category>> GetAllAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<Category>>(Categories);
    public Task<bool> ExistsByNameAsync(string name, Guid? excludeId = null, CancellationToken cancellationToken = default) => Task.FromResult(Categories.Any(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && c.Id != excludeId));
    public Task AddAsync(Category category, CancellationToken cancellationToken = default) { Categories.Add(category); return Task.CompletedTask; }
    public void Update(Category category) { }
    public void Delete(Category category) => Categories.Remove(category);
    public Task<(IReadOnlyList<Category> Items, int TotalCount)> GetPagedAsync(CategoryListFilter filter, CancellationToken cancellationToken = default) => Task.FromResult<(IReadOnlyList<Category>, int)>((Categories, Categories.Count));
    public Task<CategorySummary> GetSummaryAsync(DateTime monthStartUtc, DateTime nextMonthStartUtc, CancellationToken cancellationToken = default) => Task.FromResult(new CategorySummary(
        Categories.Count,
        Categories.Count(c => c.IsActive),
        Categories.Count(c => !c.IsActive),
        Categories.Count(c => c.CreatedAtUtc >= monthStartUtc && c.CreatedAtUtc < nextMonthStartUtc)));
}
