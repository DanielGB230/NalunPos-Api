using Microsoft.Extensions.Options;
using Pos.Api.Options;

namespace Pos.Api.Extensions;

public static class TransportSecurityExtensions
{
    /// <summary>
    /// Aplica el transporte seguro gobernado por <c>Transport:RequireHttps</c>
    /// (F1.I.2.b, ADR 0037). No depende del nombre del entorno: cualquier entorno con el
    /// flag activo emite HSTS y redirige HTTP a HTTPS.
    /// </summary>
    /// <remarks>
    /// Debe ejecutarse después de <see cref="ForwardedHeadersExtensions.UseCustomForwardedHeaders"/>
    /// para que <c>X-Forwarded-Proto</c> se respete antes de HSTS y de la redirección HTTPS.
    /// </remarks>
    public static WebApplication UseTransportSecurity(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        var settings = app.Services
            .GetRequiredService<IOptions<TransportSettings>>()
            .Value;

        if (settings.RequireHttps)
        {
            app.UseHsts();
            app.UseHttpsRedirection();
        }

        return app;
    }
}
