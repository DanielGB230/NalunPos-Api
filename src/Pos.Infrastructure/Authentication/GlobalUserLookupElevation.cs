using Microsoft.Extensions.Logging;

namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Elevación acotada de <c>AllowGlobalUserLookup</c> para una sesión de autenticación.
///
/// El restablecimiento se ejecuta siempre con <see cref="CancellationToken.None"/> para que
/// la cancelación del llamador no impida limpiar el contexto. Si el restablecimiento falla,
/// la sesión se marca como descartada y el fallo se registra; nunca se relanza desde
/// <see cref="DisposeAsync"/> para no reemplazar la excepción primaria de la operación.
/// </summary>
internal sealed class GlobalUserLookupElevation : IAsyncDisposable
{
    private readonly Func<CancellationToken, Task> _reset;
    private readonly Action _markSessionFaulted;
    private readonly ILogger _logger;
    private bool _disposed;

    public GlobalUserLookupElevation(
        Func<CancellationToken, Task> reset,
        Action markSessionFaulted,
        ILogger logger)
    {
        _reset = reset ?? throw new ArgumentNullException(nameof(reset));
        _markSessionFaulted = markSessionFaulted ?? throw new ArgumentNullException(nameof(markSessionFaulted));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            await _reset(CancellationToken.None);
        }
        catch (Exception ex)
        {
            _markSessionFaulted();
            _logger.LogError(
                ex,
                "No se pudo restablecer la elevación de autenticación; la sesión se descartará.");
        }
    }
}
