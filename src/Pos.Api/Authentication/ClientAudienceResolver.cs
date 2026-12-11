using Microsoft.Extensions.Options;
using Pos.Api.Options;
using Pos.Application.Common.Authentication;

namespace Pos.Api.Authentication;

/// <summary>
/// Implementación de <see cref="IClientAudienceResolver"/> basada en
/// <see cref="AuthAudiencesOptions"/>. Exige un único valor de <c>Origin</c> que
/// coincida exactamente con los orígenes configurados de una audiencia.
/// </summary>
public sealed class ClientAudienceResolver : IClientAudienceResolver
{
    private readonly AuthAudiencesOptions _options;

    public ClientAudienceResolver(IOptions<AuthAudiencesOptions> options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options.Value;
    }

    public bool TryResolve(HttpRequest request, out ClientAudience audience)
    {
        ArgumentNullException.ThrowIfNull(request);

        var origins = request.Headers.Origin;
        if (origins.Count != 1)
        {
            audience = default;
            return false;
        }

        return _options.TryResolve(origins[0], out audience);
    }
}
