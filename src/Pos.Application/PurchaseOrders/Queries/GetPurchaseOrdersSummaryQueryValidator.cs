using FluentValidation;

namespace Pos.Application.PurchaseOrders.Queries;

/// <summary>
/// Validador de <see cref="GetPurchaseOrdersSummaryQuery"/>.
/// No hay campos de entrada que validar: el resumen agrega los estados del tenant actual.
/// </summary>
public class GetPurchaseOrdersSummaryQueryValidator : AbstractValidator<GetPurchaseOrdersSummaryQuery>
{
    public GetPurchaseOrdersSummaryQueryValidator()
    {
        // Sin reglas: la query no tiene parámetros.
    }
}
