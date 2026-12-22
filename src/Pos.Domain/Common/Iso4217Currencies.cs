namespace Pos.Domain.Common;

/// <summary>
/// Fuente única de los códigos de moneda ISO 4217 vigentes (3 letras mayúsculas).
/// </summary>
/// <remarks>
/// Lista tomada de SIX (<c>list-one.xml</c>, publicado el 2026-09-17), sin dependencias externas.
/// Toda validación de moneda en el dominio (<see cref="ValueObjects.Money"/> y
/// <c>Tenant.BaseCurrency</c>) delega en esta clase para no duplicar el catálogo.
/// </remarks>
public static class Iso4217Currencies
{
    public const int CodeLength = 3;

    private static readonly HashSet<string> s_codes = new(StringComparer.Ordinal)
    {
        "AED", "AFN", "ALL", "AMD", "AOA", "ARS", "AUD", "AWG", "AZN", "BAM",
        "BBD", "BDT", "BHD", "BIF", "BMD", "BND", "BOB", "BOV", "BRL", "BSD",
        "BTN", "BWP", "BYN", "BZD", "CAD", "CDF", "CHE", "CHF", "CHW", "CLF",
        "CLP", "CNY", "COP", "COU", "CRC", "CUP", "CVE", "CZK", "DJF", "DKK",
        "DOP", "DZD", "EGP", "ERN", "ETB", "EUR", "FJD", "FKP", "GBP", "GEL",
        "GHS", "GIP", "GMD", "GNF", "GTQ", "GYD", "HKD", "HNL", "HTG", "HUF",
        "IDR", "ILS", "INR", "IQD", "IRR", "ISK", "JMD", "JOD", "JPY", "KES",
        "KGS", "KHR", "KMF", "KPW", "KRW", "KWD", "KYD", "KZT", "LAK", "LBP",
        "LKR", "LRD", "LSL", "LYD", "MAD", "MDL", "MGA", "MKD", "MMK", "MNT",
        "MOP", "MRU", "MUR", "MVR", "MWK", "MXN", "MXV", "MYR", "MZN", "NAD",
        "NGN", "NIO", "NOK", "NPR", "NZD", "OMR", "PAB", "PEN", "PGK", "PHP",
        "PKR", "PLN", "PYG", "QAR", "RON", "RSD", "RUB", "RWF", "SAR", "SBD",
        "SCR", "SDG", "SEK", "SGD", "SHP", "SLE", "SOS", "SRD", "SSP", "STN",
        "SVC", "SYP", "SZL", "THB", "TJS", "TMT", "TND", "TOP", "TRY", "TTD",
        "TWD", "TZS", "UAH", "UGX", "USD", "USN", "UYI", "UYU", "UYW", "UZS",
        "VED", "VES", "VND", "VUV", "WST", "XAD", "XAF", "XAG", "XAU", "XBA",
        "XBB", "XBC", "XBD", "XCD", "XCG", "XDR", "XOF", "XPD", "XPF", "XPT",
        "XSU", "XTS", "XUA", "XXX", "YER", "ZAR", "ZMW", "ZWG"
    };

    /// <summary>
    /// Indica si el código es exactamente un código ISO 4217 de 3 letras mayúsculas.
    /// No normaliza: valores en minúsculas o con espacios se rechazan.
    /// </summary>
    public static bool IsValid(string? code)
        => code is not null && code.Length == CodeLength && s_codes.Contains(code);

    /// <summary>
    /// Normaliza a mayúsculas un código de 3 caracteres y verifica que pertenezca al catálogo ISO 4217.
    /// </summary>
    public static bool TryNormalize(string? code, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            normalized = string.Empty;
            return false;
        }

        string candidate = code.ToUpperInvariant();
        if (candidate.Length != CodeLength || !s_codes.Contains(candidate))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = candidate;
        return true;
    }
}
