using System.Data.Common;
using Microsoft.Data.SqlClient;

namespace Pos.IntegrationTests.Support;

/// <summary>
/// Única puerta de entrada para inspeccionar excepciones de SQL Server en las pruebas de integración.
/// Las comprobaciones se basan en <see cref="SqlException.Number"/>, que no depende del idioma.
/// </summary>
public static class SqlExceptionAssert
{
    /// <summary>
    /// Extrae la <see cref="SqlException"/> de la cadena de excepciones y verifica su número de error.
    /// </summary>
    public static SqlException AssertSqlException(Exception exception, int expectedNumber)
    {
        var sqlException = FindSqlException(exception);
        Assert.Equal(expectedNumber, sqlException.Number);
        return sqlException;
    }

    /// <summary>
    /// Verifica que la operación fue bloqueada por un BLOCK PREDICATE de Row-Level Security.
    /// </summary>
    public static SqlException AssertBlockPredicateViolation(Exception exception)
        => AssertSqlException(exception, SqlServerErrorNumbers.BlockPredicateViolation);

    /// <summary>
    /// Verifica que la operación violó la restricción indicada (CHECK o FOREIGN KEY).
    /// El nombre de la restricción es un identificador del esquema, no un texto traducible:
    /// SQL Server nunca lo localiza. Es la única lectura de mensaje permitida y vive aquí,
    /// fuera de las pruebas, para que el escáner de arquitectura la supervise en un solo punto.
    /// </summary>
    public static SqlException AssertConstraintViolation(Exception exception, string constraintName)
    {
        var sqlException = AssertSqlException(exception, SqlServerErrorNumbers.ConstraintViolation);
        Assert.Contains(constraintName, sqlException.Message, StringComparison.OrdinalIgnoreCase);
        return sqlException;
    }

    /// <summary>
    /// Recorre la cadena de excepciones internas hasta encontrar la <see cref="SqlException"/>.
    /// </summary>
    public static SqlException FindSqlException(Exception? exception)
    {
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is SqlException sqlException)
            {
                return sqlException;
            }
        }

        throw new InvalidOperationException(
            $"La excepción '{exception?.GetType().FullName ?? "null"}' no contiene una SqlException en su cadena de InnerException; " +
            "no se puede verificar el número de error de SQL Server.");
    }
}
