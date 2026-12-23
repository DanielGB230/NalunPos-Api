using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Domain.Entities;
using Pos.Domain.Enums;
using Pos.Domain.Interfaces;

namespace Pos.Infrastructure.Persistence.Services;

/// <summary>
/// Implementación de <see cref="IInitialStockProvisioner"/> que reutiliza los
/// repositorios y entidades del módulo de Inventario. No confirma cambios: el
/// handler de Productos guarda todo en la misma transacción.
/// </summary>
public sealed class InitialStockProvisioner : IInitialStockProvisioner
{
    public const string DefaultWarehouseNotFoundCode = "Product.InitialStockWarehouseNotFound";

    private readonly IWarehouseRepository _warehouseRepository;
    private readonly IStockLevelRepository _stockLevelRepository;
    private readonly IInventoryRepository _inventoryRepository;
    private readonly TimeProvider _timeProvider;

    public InitialStockProvisioner(
        IWarehouseRepository warehouseRepository,
        IStockLevelRepository stockLevelRepository,
        IInventoryRepository inventoryRepository,
        TimeProvider timeProvider)
    {
        _warehouseRepository = warehouseRepository ?? throw new ArgumentNullException(nameof(warehouseRepository));
        _stockLevelRepository = stockLevelRepository ?? throw new ArgumentNullException(nameof(stockLevelRepository));
        _inventoryRepository = inventoryRepository ?? throw new ArgumentNullException(nameof(inventoryRepository));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<Result> AddInitialStockAsync(
        Guid tenantId,
        Guid productId,
        decimal quantity,
        CancellationToken cancellationToken = default)
    {
        if (tenantId == PlatformScope.TenantId)
        {
            return Result.Failure(DomainError.Validation(
                "Product.InvalidTenant",
                "El ID del tenant es requerido para registrar el stock inicial."));
        }

        if (productId == Guid.Empty)
        {
            return Result.Failure(DomainError.Validation(
                "Product.Invalid",
                "El ID del producto es requerido para registrar el stock inicial."));
        }

        if (quantity <= 0)
        {
            return Result.Failure(DomainError.Validation(
                "Product.InitialStockInvalid",
                "El stock inicial debe ser mayor a 0."));
        }

        Warehouse? defaultWarehouse = await _warehouseRepository.GetDefaultAsync(cancellationToken);
        if (defaultWarehouse is null || defaultWarehouse.TenantId != tenantId)
        {
            return Result.Failure(DomainError.Conflict(
                DefaultWarehouseNotFoundCode,
                "No se encontró un almacén activo por defecto para registrar el stock inicial."));
        }

        StockLevel stockLevel = StockLevel.Create(tenantId, productId, defaultWarehouse.Id);
        stockLevel.Increment(quantity);
        await _stockLevelRepository.AddAsync(stockLevel, cancellationToken);

        InventoryMovement movement = InventoryMovement.Record(
            productId: productId,
            warehouseId: defaultWarehouse.Id,
            quantity: quantity,
            movementType: InventoryMovementType.Adjustment,
            referenceId: null,
            notes: "Stock inicial al crear el producto",
            timeProvider: _timeProvider);
        await _inventoryRepository.AddMovementAsync(movement, cancellationToken);

        return Result.Success();
    }
}
