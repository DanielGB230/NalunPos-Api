using Microsoft.EntityFrameworkCore;
using Pos.Application.Common.Interfaces;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Sequences;

/// <summary>
/// Implementación EF Core de <see cref="ITransactionManager"/> sobre la conexión
/// del <see cref="PosDbContext"/> del request. Usa la estrategia de ejecución del
/// proveedor para que una transacción iniciada por la aplicación siga siendo
/// compatible con los reintentos automáticos de SQL Server.
/// </summary>
public sealed class EfTransactionManager : ITransactionManager
{
    private readonly PosDbContext _context;

    public EfTransactionManager(PosDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<T> ExecuteInTransactionAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);

        var strategy = _context.Database.CreateExecutionStrategy();

        return await strategy.ExecuteAsync(
            async token =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(token);
                T result = await operation(token);
                await transaction.CommitAsync(token);
                return result;
            },
            cancellationToken);
    }
}
