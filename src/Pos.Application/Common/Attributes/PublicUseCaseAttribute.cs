using System;

namespace Pos.Application.Common.Attributes;

[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = true)]
public sealed class PublicUseCaseAttribute : Attribute
{
    /// <summary>Indica que el flujo público puede responder 401 por credenciales o estado.</summary>
    public bool ReturnsUnauthorized { get; init; }

    /// <summary>Indica que el flujo público puede responder 403 por credenciales o estado.</summary>
    public bool ReturnsForbidden { get; init; }
}
