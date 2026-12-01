namespace Pos.IntegrationTests.Support;

/// <summary>
/// Números de error oficiales de SQL Server usados por las pruebas de integración.
/// Las aserciones comparan el número (<see cref="Microsoft.Data.SqlClient.SqlException.Number"/>),
/// que es estable e independiente del idioma de la sesión, y nunca el texto del mensaje,
/// que SQL Server localiza según el idioma configurado en la instancia o en la conexión.
/// </summary>
public static class SqlServerErrorNumbers
{
    /// <summary>
    /// Violación de un BLOCK PREDICATE de Row-Level Security.
    /// Documentado por Microsoft en «Database Engine events and errors (31000 to 41399)»,
    /// error 33504: la operación intentada falla porque el objeto de destino tiene un
    /// block predicate que entra en conflicto con la operación.
    /// https://learn.microsoft.com/sql/relational-databases/errors-events/database-engine-events-and-errors-31000-to-41399
    /// </summary>
    public const int BlockPredicateViolation = 33504;

    /// <summary>
    /// Violación de una restricción CHECK o FOREIGN KEY.
    /// Documentado por Microsoft en «Database Engine events and errors (0 to 999)»,
    /// error 547: la instrucción entra en conflicto con la restricción indicada.
    /// https://learn.microsoft.com/sql/relational-databases/errors-events/database-engine-events-and-errors-0-to-999
    /// </summary>
    public const int ConstraintViolation = 547;
}
