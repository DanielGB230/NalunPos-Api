using System.ComponentModel.DataAnnotations;
using Pos.Application.Common.Authentication;

namespace Pos.Application.Common.Options;

/// <summary>
/// Opciones del bloqueo progresivo por cuenta. Se registran y validan en Program.cs
/// con <c>ValidateDataAnnotations()</c> + <c>ValidateOnStart()</c>, de modo que
/// <c>IStartupValidator</c> detiene el arranque si la política es inconsistente.
/// </summary>
public class LoginLockoutOptions : IValidatableObject
{
    public const string SectionName = "LoginLockout";

    /// <summary>
    /// Fallos consecutivos necesarios para activar el bloqueo. Por defecto 5.
    /// </summary>
    [Range(1, 100, ErrorMessage = "MaxFailedAttempts debe estar entre 1 y 100.")]
    public int MaxFailedAttempts { get; set; } = 5;

    /// <summary>
    /// Duración del primer bloqueo, en segundos. Por defecto 60.
    /// </summary>
    [Range(1, 86400, ErrorMessage = "BaseLockoutSeconds debe estar entre 1 y 86400.")]
    public int BaseLockoutSeconds { get; set; } = 60;

    /// <summary>
    /// Factor de crecimiento exponencial de la duración por cada fallo adicional
    /// una vez alcanzado el umbral. Por defecto 2.0.
    /// </summary>
    [Range(1.0, 10.0, ErrorMessage = "GrowthFactor debe estar entre 1.0 y 10.0.")]
    public double GrowthFactor { get; set; } = 2.0;

    /// <summary>
    /// Tope absoluto de duración de un bloqueo, en segundos. Por defecto 900 (15 minutos).
    /// Acota el daño de un atacante que intenta bloquear una cuenta ajena de forma indefinida.
    /// </summary>
    [Range(1, 86400, ErrorMessage = "MaxLockoutSeconds debe estar entre 1 y 86400.")]
    public int MaxLockoutSeconds { get; set; } = 900;

    public LoginLockoutPolicy ToPolicy() => new(
        MaxFailedAttempts,
        TimeSpan.FromSeconds(BaseLockoutSeconds),
        GrowthFactor,
        TimeSpan.FromSeconds(MaxLockoutSeconds));

    public IEnumerable<ValidationResult> Validate(ValidationContext validationContext)
    {
        if (MaxLockoutSeconds < BaseLockoutSeconds)
        {
            yield return new ValidationResult(
                $"MaxLockoutSeconds ({MaxLockoutSeconds}) debe ser mayor o igual que BaseLockoutSeconds ({BaseLockoutSeconds}), de modo que el tope nunca recorte el primer bloqueo.",
                [nameof(MaxLockoutSeconds), nameof(BaseLockoutSeconds)]);
        }
    }
}
