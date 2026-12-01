using Pos.Domain.ValueObjects;

namespace Pos.Application.Common.Interfaces;

/// <summary>
/// Hash ficticio precalculado con los mismos parámetros Argon2id que las contraseñas reales.
/// Permite ejecutar una verificación de coste equivalente cuando el usuario no existe,
/// está inactivo o está bloqueado, sin revelar su existencia por el tiempo de respuesta.
/// La implementación se registra como singleton para calcular el hash una sola vez.
/// </summary>
public interface IDummyPasswordHash
{
    PasswordHash Value { get; }
}
