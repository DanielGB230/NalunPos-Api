using Pos.Domain.Common;

namespace Pos.Application.Common.Authorization;

/// <summary>
/// Política de concesión de permisos para roles de tenant.
/// Impide dos clases de escalada de privilegios:
/// <list type="number">
/// <item>conceder permisos fuera del catálogo cerrado de tenant (incluidos los de plataforma),</item>
/// <item>conceder permisos que el actor no posee.</item>
/// </list>
/// </summary>
public interface IRolePermissionGrantPolicy
{
    /// <summary>
    /// Valida que el actor autenticado pueda conceder exactamente el conjunto de permisos indicado.
    /// Devuelve <c>null</c> cuando la concesión es válida; en caso contrario, el error de dominio.
    /// </summary>
    Task<DomainError?> ValidateGrantAsync(
        IReadOnlyCollection<string> permissions,
        CancellationToken cancellationToken = default);
}
