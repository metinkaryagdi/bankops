using Asp.Versioning;
using BankOps.Modules.Approval.Application.Decisions;
using BankOps.Modules.Approval.Application.Queries;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.Approval.Api;

[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/approvals")]
[Authorize]
public sealed class ApprovalsController(ISender sender) : BankOpsControllerBase
{
    /// <summary>Karar bekleyen talepler. Kullanicinin kendi actigi talepler karar verilemez olarak isaretlenir.</summary>
    [HttpGet("pending")]
    [ProducesResponseType(typeof(IReadOnlyList<ApprovalListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Pending(
        [FromQuery] string? requestType,
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ListPendingApprovalsQuery(requestType, branchId), cancellationToken));

    [HttpGet("history")]
    [ProducesResponseType(typeof(IReadOnlyList<ApprovalListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> History(
        [FromQuery] int take = 50,
        [FromQuery] Guid? branchId = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new ListApprovalHistoryQuery(take, branchId), cancellationToken));

    /// <summary>
    /// Onay. Maker ile checker ayni kisiyse 403 <c>approval.segregation_of_duties</c> doner —
    /// bu kural aggregate icindedir, hicbir yoldan atlanamaz.
    /// </summary>
    [HttpPost("{approvalRequestId:guid}/approve")]
    [Authorize(Policy = BankOpsPolicies.ApprovalDecision)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Approve(
        Guid approvalRequestId,
        [FromBody] DecisionRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(
            new ApproveRequestCommand(approvalRequestId, request.Comment), cancellationToken));

    [HttpPost("{approvalRequestId:guid}/reject")]
    [Authorize(Policy = BankOpsPolicies.ApprovalDecision)]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Reject(
        Guid approvalRequestId,
        [FromBody] DecisionRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(
            new RejectRequestCommand(approvalRequestId, request.Comment ?? string.Empty), cancellationToken));

    /// <summary>
    /// Talebi olusturan kullanici kendi talebini geri ceker. Karar yetkisi GEREKMEZ
    /// (checker rolu aranmaz) ama aggregate yalnizca maker'in geri cekmesine izin verir.
    /// </summary>
    [HttpPost("{approvalRequestId:guid}/withdraw")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Withdraw(
        Guid approvalRequestId,
        [FromBody] DecisionRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(
            new WithdrawRequestCommand(approvalRequestId, request.Comment ?? string.Empty), cancellationToken));

    // ------------------------------------------------------------------ Kural yonetimi

    [HttpGet("rules")]
    [ProducesResponseType(typeof(IReadOnlyList<ApprovalRuleListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Rules(CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ListApprovalRulesQuery(), cancellationToken));

    [HttpPut("rules/{ruleId:guid}")]
    [Authorize(Policy = BankOpsPolicies.AdminOnly)]
    public async Task<IActionResult> UpdateRule(
        Guid ruleId,
        [FromBody] UpdateRuleRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new UpdateApprovalRuleCommand(
            ruleId, request.MinAmount, request.RequiredRole, request.Priority,
            request.Description, request.IsActive), cancellationToken));

    public sealed record DecisionRequest(string? Comment);

    public sealed record UpdateRuleRequest(
        decimal MinAmount,
        string RequiredRole,
        int Priority,
        string Description,
        bool IsActive);
}
