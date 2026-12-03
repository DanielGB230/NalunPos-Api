using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Pos.Api.Options;

namespace Pos.Api.Extensions;

public static class ForwardedHeadersExtensions
{
    /// <summary>
    /// Configura UseForwardedHeaders con proxies/redes conocidas desde las opciones ya validadas.
    /// Fail-closed: sin configuración, solo se confía en loopback (127.0.0.1, ::1).
    /// NUNCA se limpian KnownProxies/KnownIPNetworks — eso abriría la IP-spoofing total.
    /// La advertencia de Production sin proxies/redes se emite aquí, exactamente una vez,
    /// porque es el punto donde el pipeline conoce el entorno (F1.I.2.b).
    /// </summary>
    public static WebApplication UseCustomForwardedHeaders(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var settings = app.Services
            .GetRequiredService<IOptions<ForwardedHeadersSettings>>()
            .Value;

        if (ForwardedHeadersRules.ShouldWarnAboutEmptyTrustedProxies(
                settings,
                app.Environment.IsProduction()))
        {
            var logger = app.Services
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(ForwardedHeadersExtensions).FullName!);

            logger.LogWarning(
                "ForwardedHeaders no tiene KnownProxies ni KnownNetworks en Production. " +
                "Sólo se confiará en loopback; si la API está detrás de un proxy, " +
                "X-Forwarded-For y X-Forwarded-Proto se ignorarán y la IP real del cliente " +
                "no se propagará. Configure ForwardedHeaders:KnownProxies o " +
                "ForwardedHeaders:KnownNetworks.");
        }

        var options = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = settings.ForwardLimit
            // Los valores por defecto incluyen loopback (127.0.0.1, ::1). No se limpian.
        };

        // Agregar proxies individuales conocidos desde configuración
        foreach (var proxyIp in settings.KnownProxies)
        {
            options.KnownProxies.Add(IPAddress.Parse(proxyIp));
        }

        // Agregar redes conocidas (CIDR) desde configuración — usar KnownIPNetworks (.NET 10)
        foreach (var cidr in settings.KnownNetworks)
        {
            options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
        }

        app.UseForwardedHeaders(options);
        return app;
    }
}
