using Asp.Versioning;
using BankOps.Modules.Loan.Application.Applications;
using BankOps.Modules.Loan.Application.Queries;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.Loan.Api;

/// <summary>
/// Kredi sureci: <c>Draft → UnderReview → RiskScored → PendingApproval → Approved/Rejected → Disbursed</c>.
/// Her adim ayri bir uctur; gecersiz gecisler 409 <c>loan.invalid_transition</c> ile reddedilir.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/loans/applications")]
[Authorize(Policy = BankOpsPolicies.LoanOperations)]
public sealed class LoanApplicationsController(ISender sender) : BankOpsControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<LoanApplicationListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] LoanApplicationStatus? status,
        [FromQuery] Guid? branchId,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new ListLoanApplicationsQuery(status, branchId, take), cancellationToken));

    [HttpGet("{applicationId:guid}")]
    [ProducesResponseType(typeof(LoanApplicationDetail), StatusCodes.Status200OK)]
    public async Task<IActionResult> Get(Guid applicationId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new GetLoanApplicationQuery(applicationId), cancellationToken));

    [HttpPost]
    [ProducesResponseType(typeof(CreateLoanApplicationResponse), StatusCodes.Status201Created)]
    public async Task<IActionResult> Create(
        [FromBody] CreateLoanApplicationCommand command,
        CancellationToken cancellationToken) =>
        FromResult(
            await sender.Send(command, cancellationToken),
            response => CreatedAtAction(
                nameof(Get), new { applicationId = response.ApplicationId, version = "1.0" }, response));

    [HttpPost("{applicationId:guid}/submit")]
    public async Task<IActionResult> Submit(Guid applicationId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new SubmitLoanApplicationCommand(applicationId), cancellationToken));

    /// <summary>Risk skorlamasi. Skor otomatik red esiginin altindaysa basvuru dogrudan reddedilir.</summary>
    [HttpPost("{applicationId:guid}/score")]
    [ProducesResponseType(typeof(LoanScoringResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Score(Guid applicationId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ScoreLoanApplicationCommand(applicationId), cancellationToken));

    /// <summary>Esik ustundeyse maker-checker kuyruguna dusurur, degilse dogrudan onaylar.</summary>
    [HttpPost("{applicationId:guid}/route")]
    [ProducesResponseType(typeof(LoanRoutingResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Route(Guid applicationId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new RouteLoanForDecisionCommand(applicationId), cancellationToken));

    /// <summary>Kullandirim: defterde GL borc / musteri hesabi alacak kaydi olusturur.</summary>
    [HttpPost("{applicationId:guid}/disburse")]
    [ProducesResponseType(typeof(DisburseLoanResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> Disburse(
        Guid applicationId,
        [FromBody] DisburseRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(
            new DisburseLoanCommand(applicationId, request.TargetAccountId), cancellationToken));

    public sealed record DisburseRequest(Guid TargetAccountId);
}
