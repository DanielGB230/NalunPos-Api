namespace Pos.Domain.Enums;

/// <summary>
/// Orden determinista admitido por el listado de Tenants.
/// Todos los órdenes desempatan por <c>Id</c> para que la paginación sea estable
/// incluso cuando varias filas comparten la misma fecha de creación o nombre.
/// </summary>
public enum TenantListSort
{
    /// <summary>Más recientes primero (comportamiento por defecto).</summary>
    CreatedDesc = 0,

    /// <summary>Más antiguos primero.</summary>
    CreatedAsc = 1,

    /// <summary>Nombre ascendente.</summary>
    NameAsc = 2
}
