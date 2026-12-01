using Pos.Application.Common.Authentication;
using Pos.Application.Common.Interfaces;

namespace Pos.IntegrationTests.Fixtures;

/// <summary>
/// Implementación No-Op de <see cref="ILoginLockoutStore"/> exclusiva para pruebas de HTTP
/// que configuran <c>UseInMemoryDatabase</c> (ej. <see cref="CustomWebApplicationFactory"/>).
///
/// El proveedor InMemory no soporta SQL crudo y el bloqueo real se apoya en una única
/// sentencia <c>UPDATE</c> atómica bajo RLS. La persistencia real, el crecimiento, el tope,
/// la concurrencia y la auditoría se verifican contra SQL Server en
/// <see cref="AuthLoginLockoutSqlServerIntegrationTests"/>; aquí el login solo necesita
/// que el puerto exista para no romper el contrato del handler.
/// </summary>
public sealed class NoOpLoginLockoutStore : ILoginLockoutStore
{
    public Task RegisterFailedAttemptAsync(
        Guid userId,
        Guid? tenantId,
        LoginLockoutPolicy policy,
        CancellationToken cancellationToken = default) => Task.CompletedTask;

    public Task ResetAsync(Guid userId, CancellationToken cancellationToken = default) => Task.CompletedTask;
}
