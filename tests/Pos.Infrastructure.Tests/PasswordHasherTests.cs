using Pos.Infrastructure.Authentication;
using Pos.Domain.ValueObjects;
using Xunit;

namespace Pos.Infrastructure.Tests;

public class PasswordHasherTests
{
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
    public void VerifyPassword_WhenKeyDerivationThrowsNonFormatException_Propagates()
    {
        // Arrange: una falla de infraestructura (p. ej. OOM al reservar los 64 MB de Argon2)
        // no es un hash malformado y NO debe convertirse en "contraseña inválida".
        var hasher = new PasswordHasher(
            (_, _) => throw new SimulatedDerivationException("fallo simulado de derivación"));
        string wellFormedArgon2Hash = BuildArgon2Hash(salt: new byte[16], expectedHash: new byte[32]);

        // Act
        var exception = Assert.Throws<SimulatedDerivationException>(
            () => hasher.VerifyPassword("password", wellFormedArgon2Hash));

        // Assert
        Assert.Equal("fallo simulado de derivación", exception.Message);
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

    private static string BuildArgon2Hash(byte[] salt, byte[] expectedHash)
    {
        return "$argon2id$v=19$m=65536,t=3,p=1$" +
               Convert.ToBase64String(salt) + "$" +
               Convert.ToBase64String(expectedHash);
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
