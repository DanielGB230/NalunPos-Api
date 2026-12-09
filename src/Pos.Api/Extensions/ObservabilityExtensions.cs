using System.Text.Json;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;
using OpenTelemetry.Trace;

namespace Pos.Api.Extensions;

public static class ObservabilityExtensions
{
    public static IServiceCollection AddCustomObservability(this IServiceCollection services, ILoggingBuilder logging)
    {
        logging.ClearProviders();
        logging.AddJsonConsole(options =>
        {
            options.IncludeScopes = true;
            options.JsonWriterOptions = new JsonWriterOptions
            {
                Indented = false
            };
        });

        // En Development la consola usa el formateador 'simple' (una sola línea y
        // timestamp corto) para legibilidad local. No puede fijarse solo desde
        // appsettings.Development.json porque AddJsonConsole establece FormatterName
        // en código; un post-configurador lo sobrescribe únicamente en Development y
        // el resto de entornos conserva el JSON estructurado.
        services.TryAddEnumerable(
            ServiceDescriptor.Singleton<IPostConfigureOptions<ConsoleLoggerOptions>, DevelopmentConsoleFormatterPostConfigure>());

        services.AddOpenTelemetry()
            .WithTracing(tracing => tracing
                .AddSource("Pos.Api")
                .AddAspNetCoreInstrumentation(options => options.RecordException = true)
                .AddHttpClientInstrumentation()
                .AddConsoleExporter());

        return services;
    }
}

/// <summary>
/// Sobrescribe el formateador de consola a <c>simple</c> únicamente en Development.
/// </summary>
/// <remarks>
/// <c>AddJsonConsole</c> fija <see cref="ConsoleLoggerOptions.FormatterName"/> en código,
/// después del binding de configuración, por lo que <c>Logging:Console:FormatterName</c>
/// de <c>appsettings.Development.json</c> no puede imponerse. Un post-configurador sí se
/// ejecuta después de todos los configuradores y deja intacto el JSON en
/// Producción, Staging y Testing.
/// </remarks>
internal sealed class DevelopmentConsoleFormatterPostConfigure(IHostEnvironment environment)
    : IPostConfigureOptions<ConsoleLoggerOptions>
{
    public void PostConfigure(string? name, ConsoleLoggerOptions options)
    {
        if (environment.IsDevelopment())
        {
            options.FormatterName = ConsoleFormatterNames.Simple;
        }
    }
}
