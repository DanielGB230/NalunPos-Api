using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Authentication;
using Pos.Api.Extensions;
using Pos.Application.Authentication;
using Pos.Application.Authentication.Commands.Login;
using Pos.Application.Authentication.Commands.Logout;
using Pos.Application.Authentication.Commands.RefreshToken;
using Pos.Application.Authentication.Queries.GetCurrentUser;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;

namespace Pos.Api.Controllers;

/// <summary>
/// Controlador de Autenticación del Sistema POS SaaS.
/// Ultra-delgado: Delega el 100% de la ejecución a IDispatcher.
/// No accede a <c>result.Value</c> directamente (usa extensiones en <c>Pos.Api/Extensions</c>).
/// La audiencia se resuelve exclusivamente del encabezado <c>Origin</c> mediante
/// <see cref="IClientAudienceResolver"/>: nunca del body ni de una cabecera propia.
/// </summary>
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
[Produces(System.Net.Mime.MediaTypeNames.Application.Json)]
[EnableRateLimiting("GlobalApiPolicy")]
public class AuthController : ControllerBase
{
    private readonly IDispatcher _dispatcher;
    private readonly RefreshTokenCookieWriter _cookieWriter;
    private readonly IClientAudienceResolver _audienceResolver;

    public AuthController(
        IDispatcher dispatcher,
        RefreshTokenCookieWriter cookieWriter,
        IClientAudienceResolver audienceResolver)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _cookieWriter = cookieWriter ?? throw new ArgumentNullException(nameof(cookieWriter));
        _audienceResolver = audienceResolver ?? throw new ArgumentNullException(nameof(audienceResolver));
    }

    /// <summary>
    /// Autentica a un usuario (SuperAdmin o miembro de Tenant) con sus credenciales
    /// en la audiencia del cliente. Emite la cookie HttpOnly de esa audiencia.
    /// SuperAdmin solo puede iniciar sesión en la audiencia Platform; los roles de
    /// tenant solo en la audiencia Tenant (403 <c>Auth.AudienceMismatch</c>).
    /// <c>Origin</c> ausente o desconocido → 400 <c>Auth.AudienceUnresolved</c>.
    /// Un login fallido no toca la cookie existente de esa audiencia (ADR 0032).
    /// </summary>
    /// <param name="request">Credenciales de inicio de sesión</param>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns>Respuesta con Token JWT y datos de perfil (cookie de refresh en la respuesta); en error, ProblemDetails sin tocar la cookie</returns>
    [AllowAnonymous]
    [UseCase<LoginCommand>]
    [HttpPost("login")]
    [EnableRateLimiting("AuthPolicy")]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Login(
        [FromBody] Pos.Api.Contracts.Requests.LoginRequest request,
        CancellationToken cancellationToken)
    {
        if (!_audienceResolver.TryResolve(Request, out var audience))
        {
            return await this.ToAuthProblemAsync(AuthAudienceErrors.Unresolved);
        }

        var command = new LoginCommand(
            Email: request.Email,
            Password: request.Password,
            Audience: audience);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return await this.ToAuthResultAsync(result, audience);
    }

    /// <summary>
    /// Rota el refresh token (endurecido: <c>[AllowAnonymous]</c>).
    /// Lee SOLO la cookie de la audiencia resuelta del <c>Origin</c>, valida su hash
    /// SHA-256 en BD, revalida que el usuario pertenezca a esa audiencia
    /// (403 <c>Auth.AudienceMismatch</c> sin consumir el token ni borrar la cookie),
    /// rota atómicamente en la misma FamilyId y emite un nuevo access token + refresh token.
    /// Token inexistente, expirado o revocado (reuso fuera de la ventana) → 401
    /// <c>Auth.RefreshTokenInvalid</c> y limpieza de la cookie de la audiencia (sesión irrecuperable).
    /// Reuso de token revocado → revoca toda la familia y 401 <c>Auth.RefreshTokenInvalid</c>.
    /// Usuario inactivo → 401 <c>Auth.UserInvalid</c> sin consumir el token y sin borrar
    /// la cookie (recuperable al reactivar). Tenant suspendido o inactivo → 403 sin
    /// consumir el token y sin borrar la cookie.
    /// Rotación concurrente dentro de la ventana de tolerancia → 409 sin revocar la
    /// familia, sin emitir cookie nueva y sin borrar la existente (ADR 0031).
    /// La política de limpieza se rige por el ADR 0032.
    /// </summary>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns>200 con LoginResponse y nueva cookie; 401 Auth.RefreshTokenInvalid con la cookie limpiada; 401 Auth.UserInvalid, 403 de audiencia/tenant y 409 sin tocar la cookie</returns>
    [AllowAnonymous]
    [UseCase<RefreshTokenCommand>]
    [HttpPost("refresh")]
    [EnableRateLimiting("RefreshPolicy")]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Refresh(CancellationToken cancellationToken)
    {
        if (!_audienceResolver.TryResolve(Request, out var audience))
        {
            return await this.ToAuthProblemAsync(AuthAudienceErrors.Unresolved);
        }

        string? refreshToken = Request.Cookies[_cookieWriter.CookieNameFor(audience)];
        var command = new RefreshTokenCommand(
            RefreshToken: refreshToken ?? string.Empty,
            Audience: audience);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return await this.ToAuthResultAsync(result, audience);
    }

    /// <summary>
    /// Cierra sesión de forma idempotente (<c>[AllowAnonymous]</c>).
    /// Revoca el refresh token de la cookie de la audiencia resuelta del <c>Origin</c>,
    /// borra SOLO esa cookie y retorna 204. La cookie de la otra audiencia no se toca.
    /// Siempre retorna 204 incluso si no hay cookie o el token ya está revocado.
    /// </summary>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns>204 No Content; 400 Auth.AudienceUnresolved si Origin falta o es desconocido (sin tocar cookies)</returns>
    [AllowAnonymous]
    [UseCase<LogoutCommand>]
    [HttpPost("logout")]
    [EnableRateLimiting("AuthPolicy")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Logout(CancellationToken cancellationToken)
    {
        if (!_audienceResolver.TryResolve(Request, out var audience))
        {
            return await this.ToAuthProblemAsync(AuthAudienceErrors.Unresolved);
        }

        string? refreshToken = Request.Cookies[_cookieWriter.CookieNameFor(audience)];
        var command = new LogoutCommand(RefreshToken: refreshToken);
        var result = await _dispatcher.SendAsync(command, cancellationToken);

        // Borrar SOLO la cookie de esta audiencia (idempotencia).
        _cookieWriter.ClearOnLogout(Response, audience);

        return this.ToNoContentResult(result);
    }

    /// <summary>
    /// Obtiene la identidad del usuario autenticado desde los claims del JWT.
    /// Requiere autenticación (<c>[Authorize]</c>). No consulta BD innecesariamente.
    /// </summary>
    /// <param name="cancellationToken">Token de cancelación</param>
    /// <returns>200 con CurrentUserResponse; 401 si no autenticado o identidad inconsistente</returns>
    [Authorize]
    [UseCase<GetCurrentUserQuery>]
    [HttpGet("me")]
    [ProducesResponseType(typeof(CurrentUserResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken)
    {
        var query = new GetCurrentUserQuery();
        var currentUser = await _dispatcher.QueryAsync(query, cancellationToken);
        return Ok(currentUser);
    }

    [AllowAnonymous]
    [HttpGet("ping")]
    [ProducesResponseType(typeof(string), StatusCodes.Status200OK)]
    public IActionResult Ping() => Ok("pong");
}
