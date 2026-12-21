using Microsoft.EntityFrameworkCore;
using Pos.Domain.Entities;
using Pos.Domain.Interfaces;
using Pos.Domain.Models;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Repositories;

public class CategoryRepository : ICategoryRepository
{
    private readonly PosDbContext _context;

    public CategoryRepository(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<Category?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        return await _context.Categories.FirstOrDefaultAsync(c => c.Id == id, cancellationToken);
    }

    public async Task<Category?> GetByNameAsync(string name, CancellationToken cancellationToken = default)
    {
        string normalized = name.Trim();
        return await _context.Categories.FirstOrDefaultAsync(c => EF.Functions.Like(c.Name, normalized), cancellationToken);
    }

    public async Task<IReadOnlyList<Category>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        return await _context.Categories.AsNoTracking().ToListAsync(cancellationToken);
    }

    public async Task<(IReadOnlyList<Category> Items, int TotalCount)> GetPagedAsync(
        CategoryListFilter filter,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(filter);

        var query = _context.Categories
            .AsNoTracking();

        if (filter.IsActive.HasValue)
        {
            query = query.Where(c => c.IsActive == filter.IsActive.Value);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            // LIKE con comodines literales: % y _ se escapan para que la búsqueda no
            // interprete caracteres del usuario como comodines de SQL Server.
            string pattern = $"%{SqlLikePattern.Escape(filter.SearchTerm.Trim())}%";
            query = query.Where(c =>
                EF.Functions.Like(c.Name, pattern, "\\") ||
                (c.Description != null && EF.Functions.Like(c.Description, pattern, "\\")));
        }

        // createdFrom es inclusivo: CreatedAtUtc >= createdFrom.
        if (filter.CreatedFrom.HasValue)
        {
            query = query.Where(c => c.CreatedAtUtc >= filter.CreatedFrom.Value);
        }

        // createdTo es EXCLUSIVO: CreatedAtUtc < createdTo. Con un rango [from, to) una
        // categoría creada exactamente en el límite superior nunca aparece en el intervalo.
        if (filter.CreatedTo.HasValue)
        {
            query = query.Where(c => c.CreatedAtUtc < filter.CreatedTo.Value);
        }

        int totalCount = await query.CountAsync(cancellationToken);

        // El orden desempata por Id: la paginación es estable aunque dos filas compartan nombre
        // bajo la colación vigente de SQL Server.
        var items = await query
            .OrderBy(c => c.Name)
            .ThenBy(c => c.Id)
            .Skip((filter.PageNumber - 1) * filter.PageSize)
            .Take(filter.PageSize)
            .ToListAsync(cancellationToken);

        return (items, totalCount);
    }

    public async Task<CategorySummary> GetSummaryAsync(
        DateTime monthStartUtc,
        DateTime nextMonthStartUtc,
        CancellationToken cancellationToken = default)
    {
        // UNA sola consulta agrupada: los cuatro contadores salen del mismo barrido.
        var summary = await _context.Categories
            .AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new
            {
                Total = group.Count(),
                Active = group.Count(c => c.IsActive),
                Inactive = group.Count(c => !c.IsActive),
                CreatedThisMonth = group.Count(c =>
                    c.CreatedAtUtc >= monthStartUtc && c.CreatedAtUtc < nextMonthStartUtc)
            })
            .SingleOrDefaultAsync(cancellationToken);

        return summary is null
            ? new CategorySummary(0, 0, 0, 0)
            : new CategorySummary(
                summary.Total,
                summary.Active,
                summary.Inactive,
                summary.CreatedThisMonth);
    }

    public async Task<bool> ExistsByNameAsync(string name, Guid? excludeId = null, CancellationToken cancellationToken = default)
    {
        string normalized = name.Trim();
        return await _context.Categories.AnyAsync(c => EF.Functions.Like(c.Name, normalized) && (excludeId == null || c.Id != excludeId.Value), cancellationToken);
    }

    public async Task AddAsync(Category category, CancellationToken cancellationToken = default)
    {
        await _context.Categories.AddAsync(category, cancellationToken);
    }

    public void Update(Category category)
    {
        _context.Categories.Update(category);
    }

    public void Delete(Category category)
    {
        _context.Categories.Remove(category);
    }
}
