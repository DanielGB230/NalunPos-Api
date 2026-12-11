using System.Net;

namespace Pos.IntegrationTests.Support;

/// <summary>
/// Qué se espera de la cabecera <c>Set-Cookie</c> de la cookie de refresh.
/// </summary>
public enum RefreshCookieExpectation
{
    /// <summary>La respuesta emite la cookie con un token opaco no vacío.</summary>
    Issued,

    /// <summary>La respuesta emite la cookie de limpieza (Max-Age=0 o Expires epoch).</summary>
    Cleared,

    /// <summary>La respuesta NO emite la cookie.</summary>
    Absent
}

/// <summary>
/// Único punto de verdad de las pruebas de integración para verificar la cabecera
/// <c>Set-Cookie</c> de la cookie de refresh por audiencia (<c>nalunpos_rt</c> para la
/// Web del tenant y <c>nalunpos_admin_rt</c> para el Admin de plataforma).
/// Evita repetir el parseo de cabeceras en cada prueba (ADR 0032/0041).
/// </summary>
public static class RefreshTokenCookieAssertions
{
    /// <summary>Nombre por defecto: cookie de refresh de la Web del tenant.</summary>
    public const string CookieName = Fixtures.AuthAudienceTestConfiguration.TenantCookieName;

    /// <summary>
    /// Valida la cabecera <c>Set-Cookie</c> de la cookie de refresh indicada según la
    /// expectativa y devuelve el valor crudo de la cookie cuando la respuesta la emite
    /// (<see cref="RefreshCookieExpectation.Issued"/> o <see cref="RefreshCookieExpectation.Cleared"/>).
    /// </summary>
    public static string? AssertSetCookie(
        HttpResponseMessage response,
        RefreshCookieExpectation expectation,
        string? cookieName = null)
    {
        ArgumentNullException.ThrowIfNull(response);

        string name = cookieName ?? CookieName;
        string? setCookie = response.Headers.TryGetValues("Set-Cookie", out var values)
            ? values.FirstOrDefault(v => v.StartsWith($"{name}=", StringComparison.OrdinalIgnoreCase))
            : null;

        if (expectation == RefreshCookieExpectation.Absent)
        {
            Assert.True(
                setCookie is null,
                $"La respuesta no debe emitir una cookie {name}. Set-Cookie: {setCookie ?? "<ninguna>"}");
            return null;
        }

        Assert.True(
            setCookie is not null,
            $"La respuesta debe emitir la cookie {name}. Expectativa: {expectation}.");

        string cookieValue = setCookie!.Split(';')[0][(name.Length + 1)..];

        if (expectation == RefreshCookieExpectation.Issued)
        {
            Assert.False(
                string.IsNullOrWhiteSpace(cookieValue),
                $"La cookie {name} debe transportar un token opaco no vacío. Set-Cookie: {setCookie}");
            return setCookie;
        }

        Assert.True(
            string.IsNullOrEmpty(cookieValue),
            $"La cookie de limpieza {name} debe llegar vacía. Set-Cookie: {setCookie}");
        Assert.True(
            setCookie.Contains("max-age=0", StringComparison.OrdinalIgnoreCase) ||
            setCookie.Contains("expires=thu, 01 jan 1970", StringComparison.OrdinalIgnoreCase),
            $"La cookie de limpieza {name} debe expirar de inmediato. Set-Cookie: {setCookie}");

        return setCookie;
    }
}
