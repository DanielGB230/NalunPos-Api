using Pos.Domain.Entities;
using Pos.Domain.Enums;

namespace Pos.Application.Products.DTOs;

public record ProductDto(
    Guid Id,
    string Name,
    string? Description,
    string Sku,
    string? Barcode,
    string? Brand,
    UnitOfMeasure UnitOfMeasure,
    decimal PriceAmount,
    string Currency,
    decimal? CostAmount,
    Guid CategoryId,
    bool IsActive,
    DateTime CreatedAtUtc,
    DateTime? UpdatedAtUtc
)
{
    public static ProductDto FromEntity(Product product)
    {
        return new ProductDto(
            product.Id,
            product.Name,
            product.Description,
            product.Sku.Value,
            product.Barcode?.Value,
            product.Brand,
            product.UnitOfMeasure,
            product.Price.Amount,
            product.Price.Currency,
            product.Cost?.Amount,
            product.CategoryId,
            product.IsActive,
            product.CreatedAtUtc,
            product.UpdatedAtUtc
        );
    }
}
