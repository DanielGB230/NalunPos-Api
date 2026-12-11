using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authentication;
using Pos.Application.Common.Authorization;
using Pos.Application.Common.Interfaces;
using Pos.Domain.Common;

namespace Pos.Application.Authentication.Commands.Login;

/// <summary>
/// Command para solicitar la autenticación de un usuario con credenciales (email + password)
/// en la audiencia resuelta por la API a partir del encabezado <c>Origin</c>.
/// </summary>
[AllowsNoTenant]
[PublicUseCase(ReturnsUnauthorized = true, ReturnsForbidden = true)]
public record LoginCommand(
    string Email,
    string Password,
    ClientAudience Audience
) : ICommand<Result<LoginResponse>>;
