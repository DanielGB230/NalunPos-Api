using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Authentication;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Almacenamiento de refresh tokens rotativos.
/// Todas las operaciones ejecutan sobre <see cref="RefreshToken"/> (hash SHA-256,
/// nunca token claro) dentro de un <see cref="IAuthenticationSessionScope"/> para
/// manejar el <c>SESSION_CONTEXT</c> de SQL Server bajo RLS.
/// </summary>
public class RefreshTokenStore : IRefreshTokenStore
{
    private readonly PosDbContext _dbContext;
    private readonly IAuthenticationSessionScope _sessionScope;
    private readonly TimeProvider _timeProvider;

    public RefreshTokenStore(
        PosDbContext dbContext,
        IAuthenticationSessionScope sessionScope,
        TimeProvider timeProvider)
    {
        _dbContext = dbContext ?? throw new ArgumentNullException(nameof(dbContext));
        _sessionScope = sessionScope ?? throw new ArgumentNullException(nameof(sessionScope));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
    }

    public async Task<RefreshTokenCandidate?> FindByHashAsync(
        string tokenHash,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);

        await using var session = await _sessionScope.BeginAsync(cancellationToken);
        await session.EnableGlobalUserLookupAsync(cancellationToken);
        try
        {
            var entity = await _dbContext.RefreshTokens
                .AsNoTracking()
                .FirstOrDefaultAsync(r => r.TokenHash == tokenHash, cancellationToken);

            if (entity is null)
            {
                return null;
            }

            return ToCandidate(entity);
        }
        finally
        {
            await session.DisableGlobalUserLookupAsync(cancellationToken);
        }
    }

    public async Task<DateTime> IssueAsync(
        Guid userId,
        Guid familyId,
        string tokenHash,
        TimeSpan slidingLifetime,
        TimeSpan familyAbsoluteLifetime,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);

        await using var session = await _sessionScope.BeginAsync(cancellationToken);
        await session.EnableGlobalUserLookupAsync(cancellationToken);
        try
        {
            var entity = RefreshToken.CreateInitial(
                userId,
                tokenHash,
                familyId,
                slidingLifetime,
                familyAbsoluteLifetime,
                _timeProvider);

            _dbContext.RefreshTokens.Add(entity);
            await _dbContext.SaveChangesAsync(cancellationToken);
            return entity.ExpiresAtUtc;
        }
        finally
        {
            await session.DisableGlobalUserLookupAsync(cancellationToken);
        }
    }

    public async Task RevokeAsync(
        string tokenHash,
        string reason,
        DateTime revokedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tokenHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        if (revokedAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("El instante de revocación debe ser UTC.", nameof(revokedAtUtc));
        }

        await using var session = await _sessionScope.BeginAsync(cancellationToken);
        await session.EnableGlobalUserLookupAsync(cancellationToken);
        try
        {
            int affected = await _dbContext.RefreshTokens
                .Where(r => r.TokenHash == tokenHash)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(r => r.RevokedAtUtc, revokedAtUtc)
                    .SetProperty(r => r.RevokedReason, reason), cancellationToken);

            // ExecuteUpdateAsync no dispara SaveChanges; el cambio ya se aplicó en SQL.
            // No se requiere SaveChangesAsync porque ExecuteUpdateAsync persiste directamente.
        }
        finally
        {
            await session.DisableGlobalUserLookupAsync(cancellationToken);
        }
    }

    public async Task RevokeFamilyAsync(
        Guid familyId,
        string reason,
        DateTime revokedAtUtc,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        if (revokedAtUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("El instante de revocación debe ser UTC.", nameof(revokedAtUtc));
        }

        await using var session = await _sessionScope.BeginAsync(cancellationToken);
        await session.EnableGlobalUserLookupAsync(cancellationToken);
        try
        {
            await _dbContext.RefreshTokens
                .Where(r => r.FamilyId == familyId && r.RevokedAtUtc == null)
                .ExecuteUpdateAsync(setters => setters
                    .SetProperty(r => r.RevokedAtUtc, revokedAtUtc)
                    .SetProperty(r => r.RevokedReason, reason), cancellationToken);
        }
        finally
        {
            await session.DisableGlobalUserLookupAsync(cancellationToken);
        }
    }

    public async Task<RefreshTokenRotationOutcome> RotateAsync(
        string currentTokenHash,
        string newTokenHash,
        DateTime nowUtc,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentTokenHash);
        ArgumentException.ThrowIfNullOrWhiteSpace(newTokenHash);

        if (nowUtc.Kind != DateTimeKind.Utc)
        {
            throw new ArgumentException("El instante debe ser UTC.", nameof(nowUtc));
        }

        // La estrategia de ejecución del proveedor es obligatoria: con EnableRetryOnFailure,
        // EF Core rechaza cualquier transacción iniciada por el usuario fuera de ella.
        // Todo el delegado es reejecutable: abre su propia transacción y, si falla, revierte
        // y desvincula las entidades añadidas para que el reintento no duplique inserciones.
        IExecutionStrategy strategy = _dbContext.Database.CreateExecutionStrategy();
        return await strategy.ExecuteAsync(async () =>
        {
            // El scope de sesión depende de la conexión (SESSION_CONTEXT): se establece
            // en cada intento para que un reintento nunca herede un contexto perdido.
            await using var session = await _sessionScope.BeginAsync(cancellationToken);
            await session.EnableGlobalUserLookupAsync(cancellationToken);
            try
            {
                await using var transaction = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
                RefreshToken? newEntity = null;
                try
                {
                    // Revocación condicional atómica: solo si el token aún no está revocado.
                    int revoked = await _dbContext.RefreshTokens
                        .Where(r => r.TokenHash == currentTokenHash && r.RevokedAtUtc == null)
                        .ExecuteUpdateAsync(setters => setters
                            .SetProperty(r => r.RevokedAtUtc, nowUtc)
                            .SetProperty(r => r.RevokedReason, RefreshTokenRevocationReasons.Rotated)
                            .SetProperty(r => r.ReplacedByTokenHash, newTokenHash), cancellationToken);

                    if (revoked == 0)
                    {
                        // El token ya estaba revocado: se devuelve su estado actual para que
                        // el handler distinga rotación concurrente de reuso real.
                        await transaction.RollbackAsync(cancellationToken);
                        var current = await _dbContext.RefreshTokens
                            .AsNoTracking()
                            .FirstOrDefaultAsync(r => r.TokenHash == currentTokenHash, cancellationToken);

                        RefreshTokenCandidate? currentCandidate = current is null
                            ? null
                            : ToCandidate(current);

                        return new RefreshTokenRotationOutcome(
                            Success: false,
                            CurrentToken: currentCandidate,
                            NewTokenHash: null,
                            UserId: null,
                            FamilyId: null);
                    }

                    // Recuperar UserId y FamilyId del token revocado (lectura no rastreada).
                    var oldToken = await _dbContext.RefreshTokens
                        .AsNoTracking()
                        .FirstAsync(r => r.TokenHash == currentTokenHash, cancellationToken);

                    // Insertar el nuevo token en la misma familia.
                    newEntity = RefreshToken.CreateRotated(
                        oldToken,
                        newTokenHash,
                        lifetime,
                        _timeProvider);

                    _dbContext.RefreshTokens.Add(newEntity);
                    await _dbContext.SaveChangesAsync(cancellationToken);

                    await transaction.CommitAsync(cancellationToken);

                    return new RefreshTokenRotationOutcome(
                        Success: true,
                        CurrentToken: null,
                        NewTokenHash: newTokenHash,
                        UserId: oldToken.UserId,
                        FamilyId: oldToken.FamilyId,
                        NewTokenExpiresAtUtc: newEntity.ExpiresAtUtc);
                }
                catch
                {
                    // El intento pudo añadir el token nuevo y los AuditLog del interceptor
                    // antes de fallar: se desvinculan para que el reintento no duplique
                    // inserciones. El error original se propaga sin ocultarse.
                    var addedEntries = _dbContext.ChangeTracker
                        .Entries()
                        .Where(entry => entry.State == EntityState.Added)
                        .ToList();

                    foreach (var addedEntry in addedEntries)
                    {
                        addedEntry.State = EntityState.Detached;
                    }

                    // El dispose de la transacción revierte si el rollback explícito no es
                    // posible (conexión inutilizada) y se propaga el error original.
                    throw;
                }
            }
            finally
            {
                await session.DisableGlobalUserLookupAsync(cancellationToken);
            }
        });
    }

    /// <summary>
    /// Proyección única de la entidad persistida al contrato de Application.
    /// </summary>
    private static RefreshTokenCandidate ToCandidate(RefreshToken entity) =>
        new(
            entity.TokenHash,
            entity.UserId,
            entity.FamilyId,
            entity.RevokedAtUtc is not null,
            entity.RevokedAtUtc,
            entity.ExpiresAtUtc,
            entity.RevokedReason);
}
