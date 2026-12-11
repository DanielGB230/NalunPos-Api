using Pos.Application.Common.Attributes;
using Pos.Application.Common.Authentication;
using Pos.Application.Common.Interfaces;
using Pos.Application.Authentication.Commands.Login;
using Pos.Domain.Common;

namespace Pos.Application.Authentication.Commands.RefreshToken;

/// <summary>
/// Command para rotar el refresh token (<c>[AllowAnonymous]</c> en el controlador).
/// El token claro viaja en la cookie HttpOnly de la audiencia resuelta por la API;
/// el controller lo lee y lo inyecta en el command.
/// </summary>
[AllowsNoTenant]
[PublicUseCase(ReturnsUnauthorized = true, ReturnsForbidden = true)]
public sealed record RefreshTokenCommand(
    string RefreshToken,
    ClientAudience Audience) : ICommand<Result<LoginResponse>>;
