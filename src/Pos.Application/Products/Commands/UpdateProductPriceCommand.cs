using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Products.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;

namespace Pos.Application.Products.Commands;

[RequiresTenant]
[HasPermission(Permissions.Products.Update)]
public record UpdateProductPriceCommand(
    Guid ProductId,
    decimal PriceAmount,
    decimal? CostAmount = null
) : ICommand<Result<ProductDto>>;

public class UpdateProductPriceCommandHandler : ICommandHandler<UpdateProductPriceCommand, Result<ProductDto>>
{
    private readonly IProductRepository _productRepository;
    private readonly ITenantRepository _tenantRepository;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentTenantContext _tenantContext;
    private readonly TimeProvider _timeProvider;

    public UpdateProductPriceCommandHandler(
        IProductRepository productRepository,
        ITenantRepository tenantRepository,
        IUnitOfWork unitOfWork,
        ICurrentTenantContext tenantContext,
        TimeProvider timeProvider)
    {
        _productRepository = productRepository ?? throw new ArgumentNullException(nameof(productRepository));
        _tenantRepository = tenantRepository ?? throw new ArgumentNullException(nameof(tenantRepository));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _tenantContext = tenantContext ?? throw new ArgumentNullException(nameof(tenantContext));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<ProductDto>> HandleAsync(UpdateProductPriceCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        Guid tenantId = _tenantContext.RequireTenantId();
        var product = await _productRepository.GetByIdAsync(request.ProductId, cancellationToken);
        if (product == null)
        {
            return Result.Fail<ProductDto>(DomainError.NotFound(
                "Product.NotFound",
                $"No se encontró el producto con ID '{request.ProductId}'."));
        }

        var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant == null)
        {
            return Result.Fail<ProductDto>(DomainError.NotFound(
                "Tenant.NotFound",
                $"No se encontró el tenant con ID '{tenantId}'."));
        }

        try
        {
            // El precio y el costo se expresan siempre en la moneda base inmutable
            // del tenant autenticado; nunca se acepta una divisa desde el cliente.
            var newPrice = Money.Create(request.PriceAmount, tenant.BaseCurrency);
            var newCost = request.CostAmount.HasValue ? Money.Create(request.CostAmount.Value, tenant.BaseCurrency) : null;

            product.UpdatePrice(newPrice, newCost, _timeProvider);
        }
        catch (DomainException ex)
        {
            return Result.Fail<ProductDto>(DomainError.Validation("Product.InvalidPrice", ex.Message));
        }

        _productRepository.Update(product);
        await _unitOfWork.SaveChangesAsync(cancellationToken);

        return Result.Ok(ProductDto.FromEntity(product));
    }
}
