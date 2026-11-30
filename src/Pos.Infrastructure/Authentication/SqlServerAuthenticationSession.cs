using Microsoft.Extensions.Logging;

namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Implementación concreta de <see cref="IAuthenticationSession"/> respaldada por
/// <see cref="SqlServerAuthenticationSessionScope"/>.
/// </summary>
internal sealed class SqlServerAuthenticationSession : IAuthenticationSession
{
    private readonly SqlServerAuthenticationSessionScope _scope;
    private readonly ILogger _logger;
    private readonly bool _wasConnectionClosed;
    private readonly Guid? _previousTenantId;
    private readonly int? _previousIsSuperAdmin;
    private bool _disposed;
    private bool _faulted;

    public SqlServerAuthenticationSession(
        SqlServerAuthenticationSessionScope scope,
        ILogger logger,
        bool wasConnectionClosed,
        Guid? previousTenantId,
        int? previousIsSuperAdmin)
    {
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _wasConnectionClosed = wasConnectionClosed;
        _previousTenantId = previousTenantId;
        _previousIsSuperAdmin = previousIsSuperAdmin;
    }

    public async Task<IAsyncDisposable> ElevateGlobalUserLookupAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfFaulted();

        await _scope.SetGlobalUserLookupAsync(enabled: true, cancellationToken);

        return new GlobalUserLookupElevation(
            reset: token => _scope.SetGlobalUserLookupAsync(enabled: false, token),
            markSessionFaulted: () => _faulted = true,
            _logger);
    }

    public Task SetTenantScopeAsync(Guid tenantId, CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ThrowIfFaulted();

        return _scope.SetTenantScopeAsync(tenantId, cancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        if (_faulted)
        {
            await TryCloseConnectionAsync();
            return;
        }

        try
        {
            await _scope.RestoreAsync(_previousTenantId, _previousIsSuperAdmin, CancellationToken.None);
        }
        catch (Exception ex)
        {
            _faulted = true;
            _logger.LogError(
                ex,
                "No se pudo restaurar el contexto de autenticación; la conexión se descartará.");
        }

        if (_wasConnectionClosed || _faulted)
        {
            await TryCloseConnectionAsync();
        }
    }

    private void ThrowIfFaulted()
    {
        if (_faulted)
        {
            throw new InvalidOperationException(
                "La sesión de autenticación fue descartada por un fallo al restablecer SESSION_CONTEXT.");
        }
    }

    private async Task TryCloseConnectionAsync()
    {
        try
        {
            await _scope.CloseConnectionAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(
                ex,
                "No se pudo cerrar la conexión de autenticación tras un fallo de restablecimiento.");
        }
    }
}
