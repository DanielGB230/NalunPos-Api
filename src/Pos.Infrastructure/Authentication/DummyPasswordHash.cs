using Pos.Application.Common.Interfaces;
using Pos.Domain.ValueObjects;

namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Implementación singleton de <see cref="IDummyPasswordHash"/>.
/// El hash se calcula una sola vez, de forma perezosa y thread-safe, con los mismos
/// parámetros Argon2id que <see cref="PasswordHasher"/>. No se usa un literal suelto:
/// la dependencia se inyecta y el valor procede del hasher real.
/// </summary>
public sealed class DummyPasswordHash : IDummyPasswordHash
{
    private readonly Lazy<PasswordHash> _value;

    public DummyPasswordHash(IPasswordHasher passwordHasher)
    {
        ArgumentNullException.ThrowIfNull(passwordHasher);

        _value = new Lazy<PasswordHash>(
            () => new PasswordHash(passwordHasher.HashPassword(Guid.CreateVersion7().ToString("N"))),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public PasswordHash Value => _value.Value;
}
