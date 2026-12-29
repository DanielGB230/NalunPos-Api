using Asp.Versioning;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Pos.Api.Contracts.Requests;
using Pos.Api.Extensions;
using Pos.Application.Common.Attributes;
using Pos.Application.Common.Interfaces;
using Pos.Application.Invoicing.Commands;
using Pos.Application.Invoicing.DTOs;
using Pos.Application.Invoicing.Queries;

namespace Pos.Api.Controllers.Tenant;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/invoices")]
[EnableRateLimiting("GlobalApiPolicy")]
public class InvoicesController : ControllerBase
{
    private readonly IDispatcher _dispatcher;

    public InvoicesController(IDispatcher dispatcher)
    {
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    }

    [UseCase<IssueInvoiceCommand>]
    [HttpPost]
    [EnableRateLimiting("SensitiveOperationsPolicy")]
    [ProducesResponseType(typeof(InvoiceDto), StatusCodes.Status201Created)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> IssueInvoice(
        [FromBody] IssueInvoiceRequest request,
        CancellationToken cancellationToken)
    {
        // F1.P.2-API: se nombran los argumentos conservando exactamente el mapeo posicional actual.
        // Deuda reportada: DocumentNumber no debe venir del TaxId del cliente; debe originarse en
        // una numeración correlativa del servidor (ver informe F1.P.2-API).
        var command = new IssueInvoiceCommand(
            SaleId: request.SaleId,
            DocumentType: request.DocumentType,
            DocumentNumber: request.CustomerTaxIdValue,
            CustomerTaxId: request.CustomerTaxCountryCode);

        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToCreatedResult(result, nameof(GetInvoiceById), i => i.Id);
    }

    [UseCase<GetInvoiceByIdQuery>]
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(InvoiceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetInvoiceById(Guid id, CancellationToken cancellationToken)
    {
        var query = new GetInvoiceByIdQuery(Id: id);
        var result = await _dispatcher.SendAsync(query, cancellationToken);
        return this.ToActionResult(result);
    }

    [UseCase<ReconcileInvoiceCommand>]
    [HttpPost("{id:guid}/reconcile")]
    [ProducesResponseType(typeof(InvoiceDto), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Reconcile(Guid id, CancellationToken cancellationToken)
    {
        var command = new ReconcileInvoiceCommand(InvoiceId: id);
        var result = await _dispatcher.SendAsync(command, cancellationToken);
        return this.ToActionResult(result);
    }
}
