namespace Pos.IntegrationTests.Support;

/// <summary>
/// Reloj controlable para pruebas de integración que necesitan avanzar el tiempo
/// sin <c>Task.Delay</c> ni esperas reales. Thread-safe para escenarios concurrentes.
/// </summary>
public sealed class TestTimeProvider : TimeProvider
{
    private long _utcTicks;

    public TestTimeProvider(DateTimeOffset start)
    {
        _utcTicks = start.UtcTicks;
    }

    public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _utcTicks), TimeSpan.Zero);

    public void Advance(TimeSpan delta)
    {
        Interlocked.Add(ref _utcTicks, delta.Ticks);
    }
}
