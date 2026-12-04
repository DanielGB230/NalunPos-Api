namespace Pos.Application.Tests.Support.Fakes;

using Pos.Application.Common.Interfaces;
using Pos.Domain.ValueObjects;

public sealed class FakePasswordHasher : IPasswordHasher
{
    public List<PasswordHash> VerifyCalls { get; } = [];

    public List<PasswordHash> NeedsRehashCalls { get; } = [];

    public List<string> HashCalls { get; } = [];

    /// <summary>
    /// Excepción opcional que <see cref="Verify"/> lanza para simular un fallo de
    /// infraestructura (no de formato). El handler NUNCA debe tragarla ni contar el intento.
    /// </summary>
    public Exception? VerifyException { get; set; }

    /// <summary>Resultado que devuelve <see cref="NeedsRehash"/> (por defecto, false).</summary>
    public bool NeedsRehashResult { get; set; }

    public string HashPassword(string password)
    {
        HashCalls.Add(password);
        return $"HASHED_{password}";
    }

    public bool VerifyPassword(string password, string passwordHash)
    {
        return passwordHash == $"HASHED_{password}";
    }

    public bool Verify(string password, PasswordHash passwordHash)
    {
        VerifyCalls.Add(passwordHash);
        if (VerifyException is not null)
        {
            throw VerifyException;
        }

        return passwordHash.Value == $"HASHED_{password}";
    }

    public bool NeedsRehash(PasswordHash passwordHash)
    {
        NeedsRehashCalls.Add(passwordHash);
        return NeedsRehashResult;
    }
}
