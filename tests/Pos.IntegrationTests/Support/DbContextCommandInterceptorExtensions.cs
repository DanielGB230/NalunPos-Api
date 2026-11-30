using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Pos.Infrastructure.Persistence.Context;

namespace Pos.IntegrationTests.Support;

/// <summary>
/// Registra interceptores de comandos exclusivos de pruebas (fallos inyectados) sin mezclarlos
/// con la tripleta canónica de SaveChanges (<c>AddPosSaveChangesInterceptors</c>).
/// </summary>
internal static class DbContextCommandInterceptorExtensions
{
    public static DbContextOptionsBuilder<PosDbContext> AddCommandInterceptors(
        this DbContextOptionsBuilder<PosDbContext> optionsBuilder,
        params IInterceptor[] interceptors)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(interceptors);

        return optionsBuilder.AddInterceptors(interceptors);
    }
}
