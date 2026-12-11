using Pos.Domain.Entities;

namespace Pos.Domain.Interfaces;

public interface IStockLevelRepository
{
    Task AddAsync(StockLevel stockLevel, CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene el StockLevel por la clave de negocio única (ProductId + WarehouseId + ContainerId).
    /// Usa tracking para concurrencia optimista (RowVersion).
    /// </summary>
    Task<StockLevel?> GetAsync(
        Guid productId,
        Guid warehouseId,
        Guid? containerId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene todos los niveles de stock de un almacén (para la vista de stock actual).
    /// </summary>
    Task<IReadOnlyList<StockLevel>> GetByWarehouseAsync(
        Guid warehouseId,
        CancellationToken cancellationToken = default);

    Task<(IReadOnlyList<(StockLevel StockLevel, Product Product, Warehouse Warehouse)> Items, int TotalCount)>
        GetDetailedPagedAsync(
            Guid? warehouseId,
            string? searchTerm,
            bool lowStockOnly,
            int pageNumber,
            int pageSize,
            CancellationToken cancellationToken = default);

    Task<StockLevel?> GetByIdAsync(
        Guid stockLevelId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Obtiene los niveles de stock por debajo del umbral mínimo configurado.
    /// </summary>
    Task<IReadOnlyList<StockLevel>> GetBelowThresholdAsync(
        Guid? warehouseId,
        CancellationToken cancellationToken = default);

    void Update(StockLevel stockLevel);
}
