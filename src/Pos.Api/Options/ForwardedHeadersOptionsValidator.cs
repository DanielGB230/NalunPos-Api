using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Pos.Api.Options;

/// <summary>
/// Único mecanismo de validación de <see cref="ForwardedHeadersSettings"/> (ADR 0037).
/// Las entradas mal formadas abortan el arranque con un mensaje que incluye la clave de
/// configuración ofensora. En Production sin proxies ni redes conocidas se emite una
/// advertencia: el runtime sigue en modo fail-closed (sólo loopback), pero la IP real del
/// cliente no se propagará si la API está detrás de un proxy.
/// </summary>
public sealed class ForwardedHeadersOptionsValidator : IValidateOptions<ForwardedHeadersSettings>
{
    private readonly IHostEnvironment _environment;
    private readonly ILogger<ForwardedHeadersOptionsValidator> _logger;

    public ForwardedHeadersOptionsValidator(
        IHostEnvironment environment,
        ILogger<ForwardedHeadersOptionsValidator> logger)
    {
        _environment = environment ?? throw new ArgumentNullException(nameof(environment));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public ValidateOptionsResult Validate(string? name, ForwardedHeadersSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        IReadOnlyList<string> errors = ForwardedHeadersRules.Validate(options);
        if (errors.Count > 0)
        {
            return ValidateOptionsResult.Fail(errors);
        }

        if (ForwardedHeadersRules.ShouldWarnAboutEmptyTrustedProxies(
                options,
                _environment.IsProduction()))
        {
            _logger.LogWarning(
                "ForwardedHeaders no tiene KnownProxies ni KnownNetworks en Production. " +
                "Sólo se confiará en loopback; si la API está detrás de un proxy, " +
                "X-Forwarded-For y X-Forwarded-Proto se ignorarán y la IP real del cliente " +
                "no se propagará. Configure ForwardedHeaders:KnownProxies o " +
                "ForwardedHeaders:KnownNetworks.");
        }

        return ValidateOptionsResult.Success;
    }
}
