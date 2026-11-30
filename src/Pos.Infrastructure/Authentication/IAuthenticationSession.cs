namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Sesión acotada para operaciones de autenticación que gestiona elevaciones temporales de
/// RLS en <c>SESSION_CONTEXT</c> y garantiza la restauración al desecharse.
/// </summary>
public interface IAuthenticationSession : IAsyncDisposable
{
    /// <summary>
    /// Eleva temporalmente <c>AllowGlobalUserLookup</c> mientras el objeto devuelto
    /// permanezca vivo. El restablecimiento ocurre en <see cref="IAsyncDisposable.DisposeAsync"/>
    /// y nunca reemplaza una excepción primaria.
    /// </summary>
    Task<IAsyncDisposable> ElevateGlobalUserLookupAsync(CancellationToken cancellationToken = default);

    Task SetTenantScopeAsync(Guid tenantId, CancellationToken cancellationToken = default);
}
