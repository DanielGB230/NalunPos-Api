using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;

namespace Pos.IntegrationTests.Support;

/// <summary>
/// Fija la IP remota de la conexión de <c>TestServer</c> antes de que se ejecute el pipeline
/// de la aplicación. Así se puede distinguir entre un proxy conocido y uno desconocido al
/// probar <c>ForwardedHeaders</c>, sin depender de un servidor Kestrel real.
/// </summary>
public sealed class RemoteIpStartupFilter : IStartupFilter
{
    private readonly IPAddress _remoteIpAddress;

    public RemoteIpStartupFilter(IPAddress remoteIpAddress)
    {
        _remoteIpAddress = remoteIpAddress ?? throw new ArgumentNullException(nameof(remoteIpAddress));
    }

    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next)
    {
        ArgumentNullException.ThrowIfNull(next);

        return app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = _remoteIpAddress;
                return nextMiddleware(context);
            });

            next(app);
        };
    }
}
