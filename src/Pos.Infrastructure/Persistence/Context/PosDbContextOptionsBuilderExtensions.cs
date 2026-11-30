using Microsoft.EntityFrameworkCore;

namespace Pos.Infrastructure.Persistence.Context;

/// <summary>
/// Fuente única de verdad de la configuración de SQL Server para <see cref="PosDbContext"/>.
/// Producción, herramientas de diseño y pruebas deben configurar el contexto con este
/// método para que la estrategia de reintentos, el ensamblado de migraciones y el
/// tiempo de espera de comandos nunca diverjan entre entornos.
/// </summary>
public static class PosDbContextOptionsBuilderExtensions
{
    public const int CommandTimeoutSeconds = 30;
    public const int MaxRetryCount = 3;

    public static DbContextOptionsBuilder<PosDbContext> UsePosSqlServer(
        this DbContextOptionsBuilder<PosDbContext> optionsBuilder,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ApplyPosSqlServer(optionsBuilder, connectionString);
        return optionsBuilder;
    }

    public static DbContextOptionsBuilder UsePosSqlServer(
        this DbContextOptionsBuilder optionsBuilder,
        string connectionString)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ApplyPosSqlServer(optionsBuilder, connectionString);
        return optionsBuilder;
    }

    private static void ApplyPosSqlServer(
        DbContextOptionsBuilder optionsBuilder,
        string connectionString)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);

        optionsBuilder.UseSqlServer(connectionString, sql => sql
            .MigrationsAssembly(typeof(PosDbContext).Assembly.FullName)
            .CommandTimeout(CommandTimeoutSeconds)
            .EnableRetryOnFailure(maxRetryCount: MaxRetryCount));
    }
}
