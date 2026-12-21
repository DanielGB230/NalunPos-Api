namespace Pos.Api.Contracts.Requests;

public record GetCategoriesRequest : PaginationRequest
{
    /// <summary>Término de búsqueda por nombre o descripción (máximo 100 caracteres).</summary>
    public string? SearchTerm { get; init; }

    /// <summary>Estado exacto de la categoría.</summary>
    public bool? IsActive { get; init; }

    /// <summary>
    /// Límite inferior inclusivo del rango de creación: <c>CreatedAtUtc &gt;= createdFrom</c>.
    /// Debe ser un instante UTC con offset explícito (por ejemplo, <c>2026-01-01T00:00:00Z</c>).
    /// </summary>
    public DateTime? CreatedFrom { get; init; }

    /// <summary>
    /// Límite superior EXCLUSIVO del rango de creación: <c>CreatedAtUtc &lt; createdTo</c>.
    /// Debe ser un instante UTC con offset explícito (por ejemplo, <c>2026-02-01T00:00:00Z</c>).
    /// Para un día local completo se envía el inicio del día siguiente.
    /// </summary>
    public DateTime? CreatedTo { get; init; }
}

public record CreateCategoryRequest(
    string Name,
    string? Description = null
);

public record UpdateCategoryRequest(
    string Name,
    string? Description = null
);
