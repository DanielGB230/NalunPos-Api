using System.Net;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Pos.Api.Options;

namespace Pos.Api.Extensions;

public static class ForwardedHeadersExtensions
{
    /// <summary>
    /// Configura UseForwardedHeaders con proxies/redes conocidas desde las opciones ya validadas.
    /// Fail-closed: sin configuración, solo se confía en loopback (127.0.0.1, ::1).
    /// NUNCA se limpian KnownProxies/KnownIPNetworks — eso abriría la IP-spoofing total.
    /// </summary>
    public static WebApplication UseCustomForwardedHeaders(this WebApplication app)
    {
        var settings = app.Services
            .GetRequiredService<IOptions<ForwardedHeadersSettings>>()
            .Value;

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
