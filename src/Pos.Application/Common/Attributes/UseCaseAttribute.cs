namespace Pos.Application.Common.Attributes;

/// <summary>
/// Declara un caso de uso que una acción de controlador construye y despacha.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true, Inherited = true)]
public abstract class UseCaseAttribute : Attribute
{
    public abstract Type UseCaseType { get; }
}

/// <inheritdoc cref="UseCaseAttribute" />
public sealed class UseCaseAttribute<TUseCase> : UseCaseAttribute
{
    public override Type UseCaseType => typeof(TUseCase);
}
