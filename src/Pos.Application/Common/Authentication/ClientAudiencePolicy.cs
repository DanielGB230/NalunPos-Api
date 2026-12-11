using Pos.Domain.Common;

namespace Pos.Application.Common.Authentication;

/// <summary>
/// Regla única que decide si un usuario puede operar en la audiencia indicada.
/// Fail-closed: cualquier combinación no explícitamente permitida se rechaza.
/// </summary>
public static class ClientAudiencePolicy
{
    /// <summary>
    /// Indica si el usuario pertenece a la audiencia solicitada.
    /// <list type="bullet">
    /// <item><see cref="ClientAudience.Platform"/>: SuperAdmin sin tenant.</item>
    /// <item><see cref="ClientAudience.Tenant"/>: usuario con tenant y rol distinto de SuperAdmin.</item>
    /// </list>
    /// </summary>
    /// <param name="audience">Audiencia resuelta a partir del <c>Origin</c>.</param>
    /// <param name="roleName">Nombre del rol vigente del usuario.</param>
    /// <param name="tenantId">Tenant del usuario; <c>null</c> para usuarios de plataforma.</param>
    public static bool Allows(ClientAudience audience, string roleName, Guid? tenantId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(roleName);

        return audience switch
        {
            ClientAudience.Platform =>
                tenantId is null &&
                string.Equals(roleName, PlatformRoles.SuperAdmin, StringComparison.Ordinal),
            ClientAudience.Tenant =>
                tenantId is not null &&
                !string.Equals(roleName, PlatformRoles.SuperAdmin, StringComparison.Ordinal),
            _ => false
        };
    }
}
