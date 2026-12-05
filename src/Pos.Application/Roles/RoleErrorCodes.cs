namespace Pos.Application.Roles;

/// <summary>
/// Códigos de error de dominio y validación específicos del módulo de roles.
/// </summary>
public static class RoleErrorCodes
{
    public const string NameReserved = "role.name_reserved";
    public const string AlreadyExists = "Role.AlreadyExists";
    public const string Invalid = "Role.Invalid";
    public const string PermissionNotAllowed = "Role.PermissionNotAllowed";
    public const string PermissionEscalation = "Role.PermissionEscalation";
}

