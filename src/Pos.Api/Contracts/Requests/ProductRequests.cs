using Pos.Domain.Enums;

namespace Pos.Api.Contracts.Requests;

public record GetProductsRequest : PaginationRequest
{
    /// <summary>Término de búsqueda por nombre, SKU, descripción o marca (máximo 100 caracteres).</summary>
    public string? SearchTerm { get; init; }

    /// <summary>Categoría exacta del producto.</summary>
    public Guid? CategoryId { get; init; }

    /// <summary>Estado exacto del producto.</summary>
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

public record CreateProductRequest(
    string Name,
    decimal PriceAmount,
    Guid CategoryId,
    string? Sku = null,
    string? Description = null,
    string? Barcode = null,
    decimal? CostAmount = null,
    UnitOfMeasure UnitOfMeasure = UnitOfMeasure.Unit,
    string? Brand = null,
    decimal? InitialStock = null
);

public record UpdateProductRequest(
    string Name,
    Guid CategoryId,
    string? Description = null,
    string? Barcode = null,
    string? Brand = null
);

public record UpdateProductPriceRequest(
    decimal PriceAmount
);

