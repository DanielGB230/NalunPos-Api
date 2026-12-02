using System.Net;

namespace Pos.Api.Options;

/// <summary>
/// Reglas puras de validación de <see cref="ForwardedHeadersSettings"/> (ADR 0037).
/// No leen configuración, no registran servicios y no dependen del pipeline HTTP.
/// </summary>
public static class ForwardedHeadersRules
{
    /// <summary>
    /// Valida la forma de la configuración: límite positivo, IPs válidas y redes CIDR válidas.
    /// Devuelve todos los errores encontrados, cada uno con la clave de configuración ofensora.
    /// </summary>
    public static IReadOnlyList<string> Validate(ForwardedHeadersSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        var errors = new List<string>();

        if (settings.ForwardLimit < 1)
        {
            errors.Add(
                $"{ForwardedHeadersSettings.SectionName}:ForwardLimit debe ser mayor o igual a 1.");
        }

        foreach (string proxy in settings.KnownProxies)
        {
            if (!IPAddress.TryParse(proxy, out _))
            {
                errors.Add(
                    $"{ForwardedHeadersSettings.SectionName}:KnownProxies contiene una IP inválida: '{proxy}'.");
            }
        }

        foreach (string network in settings.KnownNetworks)
        {
            if (!IPNetwork.TryParse(network, out _))
            {
                errors.Add(
                    $"{ForwardedHeadersSettings.SectionName}:KnownNetworks contiene una red CIDR inválida: '{network}'.");
            }
        }

        return errors;
    }

    /// <summary>
    /// Indica si debe advertirse que Production no declaró proxies ni redes conocidas.
    /// El runtime sigue siendo fail-closed (sólo loopback), pero el operador debe saber que
    /// detrás de un proxy la IP real del cliente no se propagará.
    /// </summary>
    public static bool ShouldWarnAboutEmptyTrustedProxies(
        ForwardedHeadersSettings settings,
        bool isProduction)
    {
        ArgumentNullException.ThrowIfNull(settings);

        return isProduction &&
               settings.KnownProxies.Count == 0 &&
               settings.KnownNetworks.Count == 0;
    }
}
