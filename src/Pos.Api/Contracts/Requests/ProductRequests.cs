using Pos.Domain.Enums;

namespace Pos.Api.Contracts.Requests;

public record GetProductsRequest : PaginationRequest
{
    public string? SearchTerm { get; init; }
    public Guid? CategoryId { get; init; }
    public bool? IsActive { get; init; }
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
    decimal PriceAmount,
    string Currency
);

