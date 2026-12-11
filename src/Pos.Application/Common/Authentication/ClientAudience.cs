namespace Pos.Application.Common.Authentication;

/// <summary>
/// Audiencia del cliente que originó una petición de sesión. Cada audiencia tiene su
/// propia cookie de refresh token, de modo que las sesiones de Admin (plataforma) y
/// Web tenant no se comparten aunque el navegador las envíe al mismo host.
/// </summary>
public enum ClientAudience
{
    /// <summary>Web del tenant (roles de tenant).</summary>
    Tenant = 0,

    /// <summary>Admin de plataforma (solo SuperAdmin).</summary>
    Platform = 1
}
