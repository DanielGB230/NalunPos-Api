using Microsoft.Extensions.Options;

namespace Pos.Api.Options;

/// <summary>
/// Único mecanismo de validación de <see cref="ForwardedHeadersSettings"/> (ADR 0037).
/// Es puro: no depende del entorno ni del logger. Las entradas mal formadas abortan el
/// arranque con un mensaje que incluye la clave de configuración ofensora. La advertencia
/// operativa de Production sin proxies/redes se emite una sola vez desde
/// <c>UseCustomForwardedHeaders</c>, donde el pipeline ya conoce el entorno.
/// </summary>
public sealed class ForwardedHeadersOptionsValidator : IValidateOptions<ForwardedHeadersSettings>
{
    public ValidateOptionsResult Validate(string? name, ForwardedHeadersSettings options)
    {
        ArgumentNullException.ThrowIfNull(options);

        IReadOnlyList<string> errors = ForwardedHeadersRules.Validate(options);
        return errors.Count > 0
            ? ValidateOptionsResult.Fail(errors)
            : ValidateOptionsResult.Success;
    }
}
