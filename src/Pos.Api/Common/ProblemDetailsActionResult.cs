using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Pos.Api.Extensions;

namespace Pos.Api.Common;

/// <summary>
/// Escribe un <see cref="ProblemDetails"/> directamente en la respuesta, sin pasar por
/// <see cref="ObjectResult"/>.
/// </summary>
/// <remarks>
/// Los controladores con <c>[Produces(application/json)]</c> aplican ese content-type a todo
/// <see cref="ObjectResult"/>, incluidos los 400 automáticos de enlace. Como el contrato de
/// error es <c>application/problem+json</c>, el resultado del enlace usa este tipo en lugar de
/// <see cref="ObjectResult"/> para que el filtro de <c>ProducesAttribute</c> no lo reescriba.
/// </remarks>
internal sealed class ProblemDetailsActionResult : IActionResult
{
    private readonly ProblemDetails _problemDetails;

    public ProblemDetailsActionResult(ProblemDetails problemDetails)
    {
        _problemDetails = problemDetails;
    }

    public Task ExecuteResultAsync(ActionContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        IProblemDetailsService problemDetailsService =
            context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();

        return problemDetailsService.WriteProblemDetailsAsync(context.HttpContext, _problemDetails);
    }
}
