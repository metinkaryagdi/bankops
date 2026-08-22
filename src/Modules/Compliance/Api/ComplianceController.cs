using Asp.Versioning;
using BankOps.Modules.Compliance.Application.Cases;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.Compliance.Api;

/// <summary>
/// Uyum/AML inceleme kuyrugu. Kayitlar Ledger event'lerinin kural motorundan gecmesiyle
/// OTOMATIK olusur; bu uclar yalnizca insan kararini alir.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/compliance")]
[Authorize(Policy = BankOpsPolicies.ComplianceReview)]
public sealed class ComplianceController(ISender sender) : BankOpsControllerBase
{
    [HttpGet("cases")]
    [ProducesResponseType(typeof(IReadOnlyList<ComplianceCaseListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListCases(
        [FromQuery] ComplianceCaseStatus? status,
        [FromQuery] RiskSeverity? minSeverity,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new ListComplianceCasesQuery(status, minSeverity, take), cancellationToken));

    [HttpGet("accounts/{accountId:guid}/observations")]
    [ProducesResponseType(typeof(IReadOnlyList<AccountObservationItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Observations(
        Guid accountId,
        [FromQuery] int take = 50,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new GetAccountObservationsQuery(accountId, take), cancellationToken));

    [HttpPost("cases/{caseId:guid}/start-review")]
    public async Task<IActionResult> StartReview(Guid caseId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new StartCaseReviewCommand(caseId), cancellationToken));

    /// <summary>
    /// Kaydin kapatilmasini talep eder. Kapatma maker-checker onayina tabidir:
    /// talebi acan uyum uzmani kendi talebini onaylayamaz.
    /// </summary>
    [HttpPost("cases/{caseId:guid}/request-release")]
    [ProducesResponseType(typeof(CaseReleaseResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> RequestRelease(
        Guid caseId,
        [FromBody] NotesRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new RequestCaseReleaseCommand(caseId, request.Notes), cancellationToken));

    /// <summary>Yukselt: hesap bloke edilir (Ledger'a <c>AccountFrozen</c> event'i dusurulur).</summary>
    [HttpPost("cases/{caseId:guid}/escalate")]
    public async Task<IActionResult> Escalate(
        Guid caseId,
        [FromBody] NotesRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new EscalateCaseCommand(caseId, request.Notes), cancellationToken));

    public sealed record NotesRequest(string Notes);
}
