using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using FluentValidation;
using Pos.Application.Products.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;

namespace Pos.Application.Products.Commands;

public class CreateProductCommandValidator : AbstractValidator<CreateProductCommand>
{
    public CreateProductCommandValidator()
    {
        RuleFor(x => x.Name)
            .NotEmpty().WithMessage("El nombre del producto es requerido.")
            .Length(2, 150).WithMessage("El nombre debe contener entre 2 y 150 caracteres.");

        RuleFor(x => x.Sku)
            .Must(sku => string.IsNullOrWhiteSpace(sku) || sku.Trim().Length is >= 3 and <= 30)
            .WithMessage("El SKU debe contener entre 3 y 30 caracteres.");

        RuleFor(x => x.PriceAmount)
            .GreaterThanOrEqualTo(0).WithMessage("El precio debe ser mayor o igual a 0.");

        RuleFor(x => x.CategoryId)
            .NotEmpty().WithMessage("La categoría es requerida.");

        RuleFor(x => x.Description)
            .MaximumLength(1000).WithMessage("La descripción no puede exceder 1000 caracteres.");

        RuleFor(x => x.Barcode)
            .MaximumLength(50).WithMessage("El código de barras no puede exceder 50 caracteres.");

        RuleFor(x => x.UnitOfMeasure)
            .IsInEnum().WithMessage("La unidad de medida no es válida.");

        RuleFor(x => x.Brand)
            .Must(brand => string.IsNullOrWhiteSpace(brand) || brand.Trim().Length <= 100)
            .WithMessage("La marca no puede exceder 100 caracteres.");

        RuleFor(x => x.InitialStock)
            .GreaterThan(0).When(x => x.InitialStock.HasValue)
            .WithMessage("El stock inicial debe ser mayor a 0.");
    }
}
