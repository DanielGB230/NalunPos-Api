using System.Text;
using Konscious.Security.Cryptography;
using Pos.Infrastructure.Authentication;
using Pos.Domain.ValueObjects;
using Xunit;

namespace Pos.Infrastructure.Tests;

public class PasswordHasherTests
{
    private const int CurrentMemorySize = 65536;
    private const int CurrentIterations = 3;
    private const int CurrentParallelism = 1;

    private readonly PasswordHasher _hasher = new();

    [Fact]
    public void HashPassword_ShouldReturnArgon2idPhcFormattedString()
    {
        // Arrange
        string password = "SuperSecretPassword123!";

        // Act
        string hash = _hasher.HashPassword(password);

        // Assert
        Assert.NotNull(hash);
        Assert.StartsWith("$argon2id$v=19$m=65536,t=3,p=1$", hash);
        Assert.NotEqual(password, hash);
    }

    [Fact]
    public void VerifyPassword_WithCorrectPassword_ShouldReturnTrue()
    {
        // Arrange
        string password = "SuperSecretPassword123!";
        string hash = _hasher.HashPassword(password);

        // Act
        bool isValid = _hasher.VerifyPassword(password, hash);

        // Assert
        Assert.True(isValid);
    }

    [Fact]
    public void VerifyPassword_WithIncorrectPassword_ShouldReturnFalse()
    {
        // Arrange
        string password = "SuperSecretPassword123!";
        string hash = _hasher.HashPassword(password);

        // Act
        bool isValid = _hasher.VerifyPassword("WrongPassword!", hash);

        // Assert
        Assert.False(isValid);
    }

    [Fact]
    public void Verify_WithPasswordHashValueObject_ShouldReturnTrueForCorrectPassword()
    {
        // Arrange
        string password = "PasswordWithValueObject123!";
        string hashString = _hasher.HashPassword(password);
        var passwordHashVo = new PasswordHash(hashString);

        // Act
        bool isValid = _hasher.Verify(password, passwordHashVo);

        // Assert
        Assert.True(isValid);
    }

    [Fact]
    public void VerifyPassword_WithLegacyLowerCostArgon2Hash_UsesParametersDeclaredInPhc()
    {
        // Arrange: hash emitido con un coste inferior (m=8192,t=2,p=1). Si Verify ignorara
        // los parámetros del PHC y derivara con las constantes del proceso, no coincidiría.
        const string password = "LegacyPassword123!";
        string legacyHash = BuildArgon2Hash(
            password,
            salt: new byte[16],
            memorySize: 8192,
            iterations: 2,
            parallelism: 1);

        // Act
        bool isValid = _hasher.VerifyPassword(password, legacyHash);

        // Assert
        Assert.True(isValid);
    }

    [Fact]
    public void VerifyPassword_WithHigherCostArgon2Hash_UsesParametersDeclaredInPhc()
    {
        // Arrange: hash emitido con más iteraciones que la política vigente (t=4).
        const string password = "StrongerPassword123!";
        string strongerHash = BuildArgon2Hash(
            password,
            salt: new byte[16],
            memorySize: CurrentMemorySize,
            iterations: 4,
            parallelism: 1);

        // Act
        bool isValid = _hasher.VerifyPassword(password, strongerHash);

        // Assert
        Assert.True(isValid);
    }

    [Fact]
    public void VerifyPassword_WhenKeyDerivationThrowsNonFormatException_Propagates()
    {
        // Arrange: una falla de infraestructura (p. ej. OOM al reservar los 64 MB de Argon2)
        // no es un hash malformado y NO debe convertirse en "contraseña inválida".
        var hasher = new PasswordHasher(
            (_, _, _, _, _) => throw new SimulatedDerivationException("fallo simulado de derivación"));
        string wellFormedArgon2Hash = BuildPhc(
            parameters: $"m={CurrentMemorySize},t={CurrentIterations},p={CurrentParallelism}",
            salt: new byte[16],
            expectedHash: new byte[32]);

        // Act
        var exception = Assert.Throws<SimulatedDerivationException>(
            () => hasher.VerifyPassword("password", wellFormedArgon2Hash));

        // Assert
        Assert.Equal("fallo simulado de derivación", exception.Message);
    }

    [Fact]
    public void VerifyPassword_WhenKeyDerivationThrowsArgumentException_PropagatesInsteadOfReturningFalse()
    {
        // Arrange: el try de VerifyPassword solo debe envolver el parseo. Una excepción de
        // configuración/derivación (ArgumentException) no puede enmascararse como contraseña inválida.
        var hasher = new PasswordHasher(
            (_, _, _, _, _) => throw new ArgumentException("parámetros de Argon2id inválidos"));
        string wellFormedArgon2Hash = BuildPhc(
            parameters: $"m={CurrentMemorySize},t={CurrentIterations},p={CurrentParallelism}",
            salt: new byte[16],
            expectedHash: new byte[32]);

        // Act
        var exception = Assert.Throws<ArgumentException>(
            () => hasher.VerifyPassword("password", wellFormedArgon2Hash));

        // Assert
        Assert.Equal("parámetros de Argon2id inválidos", exception.Message);
    }

    [Theory]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=1$solo-una-parte")]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=1$no-es-base64!!!$AAAA")]
    [InlineData("$argon2id$v=19$m=65536,t=3,p=1$AAAA$no-es-base64!!!")]
    public void VerifyPassword_WithMalformedArgon2Hash_ReturnsFalse(string malformedHash)
    {
        // Act
        bool isValid = _hasher.VerifyPassword("password", malformedHash);

        // Assert
        Assert.False(isValid);
    }

    public static IEnumerable<object[]> InvalidPhcParameterCases()
    {
        string validHash = BuildArgon2Hash(
            "password",
            salt: new byte[16],
            memorySize: CurrentMemorySize,
            iterations: CurrentIterations,
            parallelism: CurrentParallelism);

        yield return new object[] { ReplaceParameters(validHash, "m=0,t=3,p=1"), "memoria cero" };
        yield return new object[] { ReplaceParameters(validHash, "m=65536,t=0,p=1"), "iteraciones cero" };
        yield return new object[] { ReplaceParameters(validHash, "m=65536,t=3,p=0"), "paralelismo cero" };
        yield return new object[] { ReplaceParameters(validHash, "m=-1,t=3,p=1"), "memoria negativa" };
        yield return new object[] { ReplaceParameters(validHash, "m=65536,t=3"), "falta p" };
        yield return new object[] { ReplaceParameters(validHash, "m=65536,t=3,p=1,x=1"), "clave desconocida" };
        yield return new object[] { ReplaceParameters(validHash, "m=65536,t=3,p=1,p=1"), "clave duplicada" };
        yield return new object[] { ReplaceParameters(validHash, "m=1048577,t=3,p=1"), "memoria sobre el límite" };
        yield return new object[] { ReplaceParameters(validHash, "m=65536,t=65,p=1"), "iteraciones sobre el límite" };
        yield return new object[] { ReplaceParameters(validHash, "m=65536,t=3,p=65"), "paralelismo sobre el límite" };
        yield return new object[] { ReplaceParameters(validHash, "m=abc,t=3,p=1"), "memoria no numérica" };
        yield return new object[] { validHash.Replace("$v=19$", "$v=16$", StringComparison.Ordinal), "versión no soportada" };
        yield return new object[] { ReplaceHash(validHash, new byte[16]), "hash de 16 bytes" };
        yield return new object[] { ReplaceSalt(validHash, new byte[1]), "salt de 1 byte" };
        yield return new object[] { validHash + "$extra", "segmento extra" };
    }

    [Theory]
    [MemberData(nameof(InvalidPhcParameterCases))]
    public void VerifyPassword_WithInvalidPhcParameters_ReturnsFalseWithoutDeriving(string invalidHash, string caseName)
    {
        // Act: la firma PHC declara parámetros fuera de los límites explícitos; se rechaza
        // antes de reservar memoria o derivar. El caso es relevante porque un hash válido con
        // el segmento de parámetros alterado NO debe verificarse.
        bool isValid = _hasher.VerifyPassword("password", invalidHash);

        // Assert
        Assert.False(isValid, $"El caso '{caseName}' debía rechazarse.");
    }

    [Theory]
    [InlineData("corrupto")]
    [InlineData("$2a$12$!")]
    [InlineData("$9x$12$abcdefghijklmnopqrstuuuuuuuuuuuuuuuuuuuuuuuuuuu")]
    public void VerifyPassword_WithCorruptBCryptHash_ReturnsFalse(string corruptHash)
    {
        // Act
        bool isValid = _hasher.VerifyPassword("password", corruptHash);

        // Assert
        Assert.False(isValid);
    }

    [Fact]
    public void VerifyPassword_WithEmptyHash_ReturnsFalse()
    {
        // Act
        bool isValid = _hasher.VerifyPassword("password", string.Empty);

        // Assert
        Assert.False(isValid);
    }

    [Fact]
    public void NeedsRehash_WithCurrentParameters_ReturnsFalse()
    {
        // Arrange
        string hash = _hasher.HashPassword("CurrentPassword123!");

        // Act
        bool needsRehash = _hasher.NeedsRehash(new PasswordHash(hash));

        // Assert
        Assert.False(needsRehash);
    }

    [Theory]
    [InlineData(32768, 3, 1)]
    [InlineData(65536, 2, 1)]
    [InlineData(8192, 2, 1)]
    public void NeedsRehash_WithAnyCostBelowCurrentPolicy_ReturnsTrue(
        int memorySize,
        int iterations,
        int parallelism)
    {
        // Arrange
        string hash = BuildArgon2Hash(
            "LegacyPassword123!",
            salt: new byte[16],
            memorySize,
            iterations,
            parallelism);

        // Act
        bool needsRehash = _hasher.NeedsRehash(new PasswordHash(hash));

        // Assert
        Assert.True(needsRehash);
    }

    [Theory]
    [InlineData(131072, 3, 1)]
    [InlineData(65536, 4, 1)]
    [InlineData(65536, 3, 2)]
    public void NeedsRehash_WithParametersAtOrAboveCurrentPolicy_ReturnsFalse(
        int memorySize,
        int iterations,
        int parallelism)
    {
        // Arrange
        string hash = BuildArgon2Hash(
            "StrongerPassword123!",
            salt: new byte[16],
            memorySize,
            iterations,
            parallelism);

        // Act
        bool needsRehash = _hasher.NeedsRehash(new PasswordHash(hash));

        // Assert
        Assert.False(needsRehash);
    }

    [Fact]
    public void NeedsRehash_WithBcryptLegacyHash_ReturnsTrue()
    {
        // Arrange: BCrypt es legado y debe migrarse a Argon2id en el siguiente login exitoso.
        string bcryptHash = BCrypt.Net.BCrypt.HashPassword("LegacyPassword123!", workFactor: 4);

        // Act
        bool needsRehash = _hasher.NeedsRehash(new PasswordHash(bcryptHash));

        // Assert
        Assert.True(needsRehash);
    }

    [Theory]
    [InlineData("corrupto")]
    [InlineData("$argon2id$v=19$m=0,t=3,p=1$AAAA$AAAA")]
    [InlineData("$argon2id$v=16$m=65536,t=3,p=1$AAAA$AAAA")]
    public void NeedsRehash_WithMalformedOrUnsupportedHash_ReturnsTrue(string hash)
    {
        // Act
        bool needsRehash = _hasher.NeedsRehash(new PasswordHash(hash));

        // Assert
        Assert.True(needsRehash);
    }

    [Fact]
    public void NeedsRehash_DoesNotDerivePassword()
    {
        // Arrange: un hasher cuya derivación siempre falla. NeedsRehash es una comprobación
        // puramente de formato/parámetros y no debe invocar la derivación.
        var hasher = new PasswordHasher(
            (_, _, _, _, _) => throw new InvalidOperationException("NeedsRehash no debe derivar"));
        string hash = BuildArgon2Hash(
            "CurrentPassword123!",
            salt: new byte[16],
            CurrentMemorySize,
            CurrentIterations,
            CurrentParallelism);

        // Act
        bool needsRehash = hasher.NeedsRehash(new PasswordHash(hash));

        // Assert
        Assert.False(needsRehash);
    }

    private static string BuildArgon2Hash(
        string password,
        byte[] salt,
        int memorySize,
        int iterations,
        int parallelism,
        int version = 19)
    {
        using var argon2 = new Argon2id(Encoding.UTF8.GetBytes(password))
        {
            Salt = salt,
            DegreeOfParallelism = parallelism,
            Iterations = iterations,
            MemorySize = memorySize
        };

        byte[] hash = argon2.GetBytes(32);
        return BuildPhc($"m={memorySize},t={iterations},p={parallelism}", salt, hash, version);
    }

    private static string BuildPhc(string parameters, byte[] salt, byte[] expectedHash, int version = 19)
    {
        return $"$argon2id$v={version}${parameters}$" +
               Convert.ToBase64String(salt) + "$" +
               Convert.ToBase64String(expectedHash);
    }

    private static string ReplaceParameters(string phc, string parameters)
    {
        string[] parts = phc.Split('$');
        parts[3] = parameters;
        return string.Join('$', parts);
    }

    private static string ReplaceHash(string phc, byte[] hash)
    {
        string[] parts = phc.Split('$');
        parts[5] = Convert.ToBase64String(hash);
        return string.Join('$', parts);
    }

    private static string ReplaceSalt(string phc, byte[] salt)
    {
        string[] parts = phc.Split('$');
        parts[4] = Convert.ToBase64String(salt);
        return string.Join('$', parts);
    }

    /// <summary>Falla de infraestructura simulada (no reservada por el runtime).</summary>
    private sealed class SimulatedDerivationException : Exception
    {
        public SimulatedDerivationException()
        {
        }

        public SimulatedDerivationException(string message)
            : base(message)
        {
        }

        public SimulatedDerivationException(string message, Exception innerException)
            : base(message, innerException)
        {
        }
    }
}
