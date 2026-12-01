using System.Reflection;
using Pos.Domain.Entities;

namespace Pos.Application.Tests.Support;

/// <summary>
/// Prepara el estado de bloqueo de un <see cref="User"/> en pruebas unitarias.
///
/// En producción ese estado solo lo escribe <c>ILoginLockoutStore</c> con un único
/// <c>UPDATE</c> atómico bajo RLS; no existe una transición de agregado alternativa
/// (se eliminó para no mantener dos implementaciones). Este helper aplica el estado
/// ya persistido sobre la entidad para poder probar la lectura
/// (<see cref="User.IsLockedOutAt"/>) sin debilitar las aserciones del handler.
/// </summary>
public static class UserLockoutState
{
    public static User WithLockout(this User user, int failedLoginAttempts, DateTime lockoutEndUtc)
    {
        ArgumentNullException.ThrowIfNull(user);

        SetValue(user, nameof(User.FailedLoginAttempts), failedLoginAttempts);
        SetValue(user, nameof(User.LockoutEndUtc), lockoutEndUtc);
        return user;
    }

    private static void SetValue(User user, string propertyName, object value)
    {
        PropertyInfo property = typeof(User).GetProperty(propertyName)
            ?? throw new InvalidOperationException($"La entidad User no expone la propiedad {propertyName}.");

        property.SetValue(user, value);
    }
}
