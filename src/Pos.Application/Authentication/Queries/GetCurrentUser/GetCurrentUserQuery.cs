using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;

namespace Pos.Application.Authentication.Queries.GetCurrentUser;

/// <summary>
/// Query para obtener la identidad del usuario autenticado desde los claims del JWT.
/// <c>[Authorize]</c> se resuelve en el controlador. Se marca <c>[AuthenticatedOnly]</c>
/// para que el behavior de autorización verifique, en cada petición, que el usuario
/// autenticado siga existiendo y esté activo (revocación efectiva de access tokens
/// de usuarios desactivados sin esperar a su expiración natural).
/// </summary>
[AllowsNoTenant]
[AuthenticatedOnly]
public sealed record GetCurrentUserQuery : IQuery<CurrentUserResponse>;
