using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Persistence.Sequences;

/// <summary>
/// Implementación EF Core de <see cref="ITransactionManager"/> sobre la conexión
/// del <see cref="PosDbContext"/> del request. Usa la estrategia de ejecución del
/// proveedor para que una transacción iniciada por la aplicación siga siendo
/// compatible con los reintentos automáticos de SQL Server.
/// </summary>
/// <remarks>
/// Cada intento parte de un <see cref="ChangeTracker"/> limpio para que un reintento
/// no persista entidades residuales del intento fallido. Un <see cref="Result"/>
/// fallido revierte la transacción completa (incluidos contadores SQL) y un fallo al
/// confirmar no se reintenta porque el commit pudo haberse aplicado en el servidor.
/// </remarks>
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
                _context.ChangeTracker.Clear();

                await using var transaction = await _context.Database.BeginTransactionAsync(token);
                bool commitAttempted = false;

                try
                {
                    T result = await operation(token);

                    if (result is Result { IsFailure: true })
                    {
                        await transaction.RollbackAsync(token);
                        _context.ChangeTracker.Clear();
                        return result;
                    }

                    commitAttempted = true;
                    try
                    {
                        await transaction.CommitAsync(token);
                        return result;
                    }
                    catch (Exception commitException)
                    {
                        // El commit pudo haberse aplicado en el servidor antes de fallar la
                        // respuesta; reintentar la operación completa duplicaría escrituras.
                        _context.ChangeTracker.Clear();
                        await TryRollbackAsync(transaction);

                        if (commitException is OperationCanceledException)
                        {
                            throw;
                        }

                        throw new InvalidOperationException(
                            "La transacción no pudo confirmarse; el resultado es incierto y la operación no se reintentará automáticamente.",
                            commitException);
                    }
                }
                catch (Exception) when (!commitAttempted)
                {
                    _context.ChangeTracker.Clear();
                    await TryRollbackAsync(transaction);
                    throw;
                }
            },
            cancellationToken);
    }

    private static async Task TryRollbackAsync(IDbContextTransaction transaction)
    {
        try
        {
            await transaction.RollbackAsync(CancellationToken.None);
        }
        catch
        {
            // La transacción ya pudo haber sido confirmada o revertida por el servidor.
            // Se conserva la excepción original que provocó el fallo.
        }
    }
}
