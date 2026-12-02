using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace Pos.IntegrationTests.Support;

/// <summary>Entrada de log capturada en memoria por <see cref="CapturingLoggerProvider"/>.</summary>
public sealed record CapturedLogEntry(string Category, LogLevel Level, string Message);

/// <summary>
/// Proveedor de logging en memoria para afirmar advertencias de arranque sin depender de la
/// salida de consola. Se registra sólo en las pruebas que necesitan inspeccionar el log.
/// </summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly ConcurrentQueue<CapturedLogEntry> _entries = new();

    public IReadOnlyCollection<CapturedLogEntry> Entries => _entries;

    public ILogger CreateLogger(string categoryName) => new CapturingLogger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class CapturingLogger : ILogger
    {
        private readonly CapturingLoggerProvider _provider;
        private readonly string _category;

        public CapturingLogger(CapturingLoggerProvider provider, string category)
        {
            _provider = provider;
            _category = category;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);
            _provider._entries.Enqueue(new CapturedLogEntry(_category, logLevel, formatter(state, exception)));
        }
    }
}
