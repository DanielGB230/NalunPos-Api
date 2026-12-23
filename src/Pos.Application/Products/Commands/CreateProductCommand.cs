using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Application.Products.DTOs;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.Exceptions;
using Pos.Domain.Interfaces;
using Pos.Domain.ValueObjects;

namespace Pos.Application.Products.Commands;

[RequiresTenant]
[HasPermission(Permissions.Products.Create)]
public record CreateProductCommand(
    string Name,
    string? Sku,
    decimal PriceAmount,
    Guid CategoryId,
    string? Description = null,
    string? Barcode = null,
    decimal? CostAmount = null,
    UnitOfMeasure UnitOfMeasure = UnitOfMeasure.Unit,
    string? Brand = null,
    decimal? InitialStock = null
) : ICommand<Result<ProductDto>>;

public class CreateProductCommandHandler : ICommandHandler<CreateProductCommand, Result<ProductDto>>
{
    /// <summary>
    /// Límite acotado de saltos cuando un SKU generado ya existe como SKU manual.
    /// El índice único (TenantId, Sku) sigue siendo la última defensa.
    /// </summary>
    private const int MaxGeneratedSkuAttempts = 25;

    private readonly IProductRepository _productRepository;
    private readonly ICategoryRepository _categoryRepository;
    private readonly ITenantRepository _tenantRepository;
    private readonly IInitialStockProvisioner _initialStockProvisioner;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ICurrentTenantContext _tenantContext;
    private readonly ISkuGenerator _skuGenerator;
    private readonly ITransactionManager _transactionManager;
    private readonly TimeProvider _timeProvider;

    public CreateProductCommandHandler(
        IProductRepository productRepository,
        ICategoryRepository categoryRepository,
        ITenantRepository tenantRepository,
        IInitialStockProvisioner initialStockProvisioner,
        IUnitOfWork unitOfWork,
        ICurrentTenantContext tenantContext,
        ISkuGenerator skuGenerator,
        ITransactionManager transactionManager,
        TimeProvider timeProvider)
    {
        _productRepository = productRepository ?? throw new ArgumentNullException(nameof(productRepository));
        _categoryRepository = categoryRepository ?? throw new ArgumentNullException(nameof(categoryRepository));
        _tenantRepository = tenantRepository ?? throw new ArgumentNullException(nameof(tenantRepository));
        _initialStockProvisioner = initialStockProvisioner ?? throw new ArgumentNullException(nameof(initialStockProvisioner));
        _unitOfWork = unitOfWork ?? throw new ArgumentNullException(nameof(unitOfWork));
        _tenantContext = tenantContext ?? throw new ArgumentNullException(nameof(tenantContext));
        _skuGenerator = skuGenerator ?? throw new ArgumentNullException(nameof(skuGenerator));
        _transactionManager = transactionManager ?? throw new ArgumentNullException(nameof(transactionManager));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result<ProductDto>> HandleAsync(CreateProductCommand request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        var category = await _categoryRepository.GetByIdAsync(request.CategoryId, cancellationToken);
        if (category == null)
        {
            return Result.Fail<ProductDto>(DomainError.NotFound(
                "Category.NotFound",
                $"No se encontró la categoría con ID '{request.CategoryId}'."));
        }

        Guid tenantId = _tenantContext.RequireTenantId();
        var tenant = await _tenantRepository.GetByIdAsync(tenantId, cancellationToken);
        if (tenant == null)
        {
            return Result.Fail<ProductDto>(DomainError.NotFound(
                "Tenant.NotFound",
                $"No se encontró el tenant con ID '{tenantId}'."));
        }

        string baseCurrency = tenant.BaseCurrency;
        bool autoGenerateSku = string.IsNullOrWhiteSpace(request.Sku);
        Sku? manualSku = autoGenerateSku ? null : Sku.Create(request.Sku!);
        string? resolvedSku = manualSku?.Value;

        // La reserva del contador, el INSERT del producto y el stock inicial
        // comparten transacción. La moneda de precio y costo es siempre la moneda
        // base del tenant autenticado; nunca se acepta desde el cliente.
        try
        {
            return await _transactionManager.ExecuteInTransactionAsync(
                async token =>
                {
                    Sku skuVo;

                    if (autoGenerateSku)
                    {
                        Sku? generated = await GenerateUniqueSkuAsync(tenantId, token);
                        if (generated is null)
                        {
                            return Result.Fail<ProductDto>(DomainError.Conflict(
                                "Product.SkuGenerationExhausted",
                                "No se pudo generar un SKU único tras varios intentos. Proporcione un SKU manualmente."));
                        }

                        skuVo = generated;
                    }
                    else
                    {
                        skuVo = manualSku!;
                        bool skuExists = await _productRepository.ExistsBySkuAsync(skuVo, null, token);
                        if (skuExists)
                        {
                            return Result.Fail<ProductDto>(DomainError.Conflict(
                                "Product.SkuAlreadyExists",
                                $"Ya existe un producto registrado con el SKU '{skuVo.Value}'."));
                        }
                    }

                    resolvedSku = skuVo.Value;

                    Product product;
                    try
                    {
                        var priceVo = Money.Create(request.PriceAmount, baseCurrency);
                        var costVo = request.CostAmount.HasValue ? Money.Create(request.CostAmount.Value, baseCurrency) : null;
                        var barcodeVo = !string.IsNullOrWhiteSpace(request.Barcode) ? Barcode.Create(request.Barcode) : null;

                        product = Product.Create(
                            tenantId,
                            request.Name,
                            skuVo,
                            priceVo,
                            request.CategoryId,
                            request.Description,
                            barcodeVo,
                            costVo,
                            request.UnitOfMeasure,
                            request.Brand,
                            _timeProvider);
                    }
                    catch (DomainException ex)
                    {
                        return Result.Fail<ProductDto>(DomainError.Validation("Product.Invalid", ex.Message));
                    }

                    await _productRepository.AddAsync(product, token);

                    if (request.InitialStock.HasValue)
                    {
                        Result stockResult = await _initialStockProvisioner.AddInitialStockAsync(
                            tenantId,
                            product.Id,
                            request.InitialStock.Value,
                            token);
                        if (stockResult.IsFailure)
                        {
                            // No se llama SaveChanges: el producto y el stock no se persisten.
                            return Result.Fail<ProductDto>(stockResult.Error);
                        }
                    }

                    await _unitOfWork.SaveChangesAsync(token);

                    return Result.Ok(ProductDto.FromEntity(product));
                },
                cancellationToken);
        }
        catch (UniqueConstraintException)
        {
            // Última defensa del índice único (TenantId, Sku) ante carreras entre
            // dos SKU manuales o entre un manual y uno generado.
            return Result.Fail<ProductDto>(DomainError.Conflict(
                "Product.SkuAlreadyExists",
                $"Ya existe un producto registrado con el SKU '{resolvedSku}'."));
        }
    }

    private async Task<Sku?> GenerateUniqueSkuAsync(Guid tenantId, CancellationToken cancellationToken)
    {
        for (int attempt = 0; attempt < MaxGeneratedSkuAttempts; attempt++)
        {
            string candidate = await _skuGenerator.GenerateNextAsync(tenantId, cancellationToken);
            Sku sku = Sku.Create(candidate);

            bool exists = await _productRepository.ExistsBySkuAsync(sku, null, cancellationToken);
            if (!exists)
            {
                return sku;
            }
        }

        return null;
    }
}
