namespace Pos.Domain.Exceptions;

/// <summary>
/// Se lanza cuando una operación de persistencia viola un índice único.
/// La capa de infraestructura traduce el error nativo de SQL Server a esta
/// excepción independiente del proveedor antes de cruzar a Application.
/// </summary>
public class UniqueConstraintException : DomainException
{
    public UniqueConstraintException(string message) : base(message)
    {
    }

    public UniqueConstraintException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
