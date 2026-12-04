using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;
using Pos.Application.Common.Interfaces;
using Pos.Domain.ValueObjects;

namespace Pos.Infrastructure.Authentication;

/// <summary>
/// Implementación de IPasswordHasher utilizando Argon2id (ganador PHC, recomendación OWASP 2026).
/// Produce cadenas formateadas PHC que incluyen versión, parámetros, salt y hash para su verificación.
/// La verificación deriva SIEMPRE con los parámetros declarados en el hash, no con las constantes
/// de la política vigente: así un hash histórico sigue verificando tras subir el coste.
/// </summary>
public class PasswordHasher : IPasswordHasher
{
    private const int SaltSize = 16; // 128 bits
    private const int HashSize = 32; // 256 bits
    private const int DegreeOfParallelism = 1;
    private const int Iterations = 3;
    private const int MemorySize = 65536; // 64 MB

    // Límites explícitos del parseo PHC. No son la política vigente: son la frontera entre
    // "hash histórico verificable" y "cadena hostil o corrupta que no debe reservar memoria".
    private const int MinMemorySize = 1024; // 1 MiB
    private const int MaxMemorySize = 1048576; // 1 GiB
    private const int MinIterations = 1;
    private const int MaxIterations = 64;
    private const int MinParallelism = 1;
    private const int MaxParallelism = 64;

    private const string Argon2idPrefix = "$argon2id$";
    private const string SupportedVersionSegment = "v=19";

    private readonly Func<string, byte[], int, int, int, byte[]> _keyDerivation;

    public PasswordHasher()
        : this(KeyDerivation)
    {
    }

    /// <summary>
    /// Seam interno exclusivo para pruebas: permite inyectar una derivación que falle de forma
    /// determinista y comprobar que la excepción se propaga. No forma parte de la API pública.
    /// </summary>
    internal PasswordHasher(Func<string, byte[], int, int, int, byte[]> keyDerivation)
    {
        _keyDerivation = keyDerivation ?? throw new ArgumentNullException(nameof(keyDerivation));
    }

    public string HashPassword(string password)
    {
        ArgumentNullException.ThrowIfNull(password);

        byte[] salt = RandomNumberGenerator.GetBytes(SaltSize);
        byte[] hash = _keyDerivation(password, salt, MemorySize, Iterations, DegreeOfParallelism);

        string saltBase64 = Convert.ToBase64String(salt);
        string hashBase64 = Convert.ToBase64String(hash);

        return $"$argon2id$v=19$m={MemorySize},t={Iterations},p={DegreeOfParallelism}${saltBase64}${hashBase64}";
    }

    public bool VerifyPassword(string password, string passwordHash)
    {
        if (string.IsNullOrWhiteSpace(password) || string.IsNullOrWhiteSpace(passwordHash))
        {
            return false;
        }

        if (!passwordHash.StartsWith(Argon2idPrefix, StringComparison.OrdinalIgnoreCase))
        {
            return VerifyLegacyBCrypt(password, passwordHash);
        }

        // El parseo es lo ÚNICO que puede convertir un fallo en "contraseña inválida".
        // La derivación queda fuera del try: un fallo de infraestructura se propaga.
        if (!TryParseArgon2id(passwordHash, out Argon2idParameters parameters, out byte[] salt, out byte[] expectedHash))
        {
            return false;
        }

        byte[] computedHash = _keyDerivation(
            password,
            salt,
            parameters.MemorySize,
            parameters.Iterations,
            parameters.Parallelism);

        return CryptographicOperations.FixedTimeEquals(computedHash, expectedHash);
    }

    public bool Verify(string password, PasswordHash passwordHash)
    {
        if (passwordHash is null)
        {
            return false;
        }

        return VerifyPassword(password, passwordHash.Value);
    }

    public bool NeedsRehash(PasswordHash passwordHash)
    {
        if (passwordHash is null || string.IsNullOrWhiteSpace(passwordHash.Value))
        {
            return true;
        }

        string hash = passwordHash.Value;
        if (!hash.StartsWith(Argon2idPrefix, StringComparison.OrdinalIgnoreCase))
        {
            // BCrypt es legado y debe migrarse a Argon2id en el siguiente login exitoso.
            return true;
        }

        if (!TryParseArgon2id(hash, out Argon2idParameters parameters, out _, out _))
        {
            return true;
        }

        return parameters.MemorySize < MemorySize
            || parameters.Iterations < Iterations
            || parameters.Parallelism < DegreeOfParallelism;
    }

    private static bool VerifyLegacyBCrypt(string password, string passwordHash)
    {
        try
        {
            return BCrypt.Net.BCrypt.Verify(password, passwordHash);
        }
        catch (BCrypt.Net.SaltParseException)
        {
            // Hash BCrypt con formato/versión de salt inválido.
            return false;
        }
        catch (ArgumentException)
        {
            // Hash BCrypt truncado o con parámetros fuera de rango.
            return false;
        }
    }

    private static bool TryParseArgon2id(
        string passwordHash,
        out Argon2idParameters parameters,
        out byte[] salt,
        out byte[] expectedHash)
    {
        parameters = default;
        salt = [];
        expectedHash = [];

        // Formato PHC esperado: $argon2id$v=19$m=...,t=...,p=...$<salt>$<hash>
        string[] parts = passwordHash.Split('$');
        if (parts.Length != 6)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(parts[0])
            || !parts[1].Equals("argon2id", StringComparison.OrdinalIgnoreCase)
            || !parts[2].Equals(SupportedVersionSegment, StringComparison.Ordinal))
        {
            return false;
        }

        if (!TryParseParameters(parts[3], out parameters))
        {
            return false;
        }

        try
        {
            salt = Convert.FromBase64String(parts[4]);
            expectedHash = Convert.FromBase64String(parts[5]);
        }
        catch (FormatException)
        {
            return false;
        }

        return salt.Length == SaltSize && expectedHash.Length == HashSize;
    }

    private static bool TryParseParameters(string rawParameters, out Argon2idParameters parameters)
    {
        parameters = default;

        string[] segments = rawParameters.Split(',');
        if (segments.Length != 3)
        {
            return false;
        }

        if (!TryParseParameter(segments[0], 'm', out int memorySize)
            || !TryParseParameter(segments[1], 't', out int iterations)
            || !TryParseParameter(segments[2], 'p', out int parallelism))
        {
            return false;
        }

        if (memorySize < MinMemorySize || memorySize > MaxMemorySize
            || iterations < MinIterations || iterations > MaxIterations
            || parallelism < MinParallelism || parallelism > MaxParallelism)
        {
            return false;
        }

        parameters = new Argon2idParameters(memorySize, iterations, parallelism);
        return true;
    }

    private static bool TryParseParameter(string segment, char expectedKey, out int value)
    {
        value = 0;

        string[] pair = segment.Split('=');
        if (pair.Length != 2 || pair[0].Length != 1 || pair[0][0] != expectedKey)
        {
            return false;
        }

        // NumberStyles.None rechaza signo, espacios y separadores: "-1", "+1" y " 1" no son válidos.
        return int.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static byte[] KeyDerivation(
        string password,
        byte[] salt,
        int memorySize,
        int iterations,
        int degreeOfParallelism)
    {
        using var argon2 = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            DegreeOfParallelism = degreeOfParallelism,
            Iterations = iterations,
            MemorySize = memorySize
        };

        return argon2.GetBytes(HashSize);
    }

    private readonly record struct Argon2idParameters(int MemorySize, int Iterations, int Parallelism);
}
