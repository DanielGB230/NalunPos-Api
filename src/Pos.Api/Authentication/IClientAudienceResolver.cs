using Pos.Application.Common.Authentication;

namespace Pos.Api.Authentication;

/// <summary>
/// Resuelve la audiencia del cliente exclusivamente a partir del encabezado HTTP
/// <c>Origin</c>. Es la única abstracción de audiencia de la capa API: ni el body ni
/// cabeceras propias pueden alterar la audiencia. Fail-closed ante ausencia o
/// ambigüedad del encabezado.
/// </summary>
public interface IClientAudienceResolver
{
    /// <summary>
    /// Intenta resolver la audiencia de la petición.
    /// </summary>
    /// <param name="request">Petición HTTP actual.</param>
    /// <param name="audience">Audiencia resuelta cuando el método devuelve <c>true</c>.</param>
    /// <returns><c>true</c> si <c>Origin</c> identifica exactamente una audiencia configurada.</returns>
    bool TryResolve(HttpRequest request, out ClientAudience audience);
}
