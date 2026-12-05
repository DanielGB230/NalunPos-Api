using System.Collections.Frozen;
using System.Reflection;

namespace Pos.Application.Common.Authorization;

/// <summary>
/// Catálogo cerrado de permisos asignables a roles de tenant.
/// Excluye deliberadamente todo el subárbol <see cref="Permissions.Platform"/>, que solo puede
/// pertenecer al rol SuperAdmin de plataforma.
/// </summary>
/// <remarks>
/// La fuente de verdad son las constantes públicas de <see cref="Permissions"/>.
/// Cualquier permiso que no esté en este conjunto no puede concederse a un rol de tenant.
/// El catálogo se construye por reflexión para que una constante nueva quede incluida
/// automáticamente y una constante de plataforma nunca pueda colarse.
/// </remarks>
public static class TenantPermissionCatalog
{
    /// <summary>Conjunto inmutable de permisos válidos para roles de tenant.</summary>
    public static IReadOnlySet<string> All { get; } = Build();

    /// <summary>Indica si el permiso indicado pertenece al catálogo cerrado de tenant.</summary>
    public static bool Contains(string? permission)
        => !string.IsNullOrWhiteSpace(permission) && All.Contains(permission.Trim());

    private static FrozenSet<string> Build()
    {
        var permissions = new List<string>();
        Collect(typeof(Permissions), permissions);

        return permissions
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToFrozenSet(StringComparer.Ordinal);
    }

    private static void Collect(Type type, List<string> accumulator)
    {
        foreach (var nested in type.GetNestedTypes(BindingFlags.Public))
        {
            if (nested == typeof(Permissions.Platform))
            {
                continue;
            }

            Collect(nested, accumulator);
        }

        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static))
        {
            if (field.IsLiteral && field.FieldType == typeof(string))
            {
                accumulator.Add((string)field.GetRawConstantValue()!);
            }
        }
    }
}
