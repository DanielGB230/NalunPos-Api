using Pos.Domain.Common;

namespace Pos.Application.Common.Interfaces;

/// <summary>
/// Puerto para registrar el stock inicial de un producto recién creado sin que el
/// módulo de Productos dependa de repositorios internos del módulo de Inventario.
/// La implementación usa la lógica de inventario (StockLevel + InventoryMovement)
/// sobre el almacén predeterminado del tenant.
/// </summary>
public interface IInitialStockProvisioner
{
    /// <summary>
    /// Prepara el alta atómica del stock inicial: crea el <c>StockLevel</c> y registra
    /// el <c>InventoryMovement</c> en el almacén activo por defecto del tenant. Las
    /// entidades quedan pendientes de confirmar por el llamador dentro de la misma
    /// transacción (un único <c>SaveChanges</c>). Si no existe almacén por defecto
    /// devuelve un error de dominio estable sin agregar entidades.
    /// </summary>
    Task<Result> AddInitialStockAsync(
        Guid tenantId,
        Guid productId,
        decimal quantity,
        CancellationToken cancellationToken = default);
}
