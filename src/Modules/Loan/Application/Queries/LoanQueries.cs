using BankOps.Modules.Loan.Domain;
using BankOps.Modules.Loan.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Loan.Application.Queries;

public sealed record LoanApplicationListItem(
    Guid ApplicationId,
    string ApplicationNumber,
    string CustomerName,
    decimal RequestedAmount,
    string Currency,
    int TermMonths,
    decimal MonthlyInstallment,
    LoanApplicationStatus Status,
    int? RiskScore,
    string? RiskGrade,
    Guid BranchId,
    Guid LoanOfficerId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc,
    IReadOnlyList<LoanApplicationStatus> AvailableTransitions);

public sealed record ListLoanApplicationsQuery(LoanApplicationStatus? Status = null, Guid? BranchId = null, int Take = 100)
    : IRequest<Result<IReadOnlyList<LoanApplicationListItem>>>;

internal sealed class ListLoanApplicationsQueryHandler(LoanDbContext dbContext, ICurrentUser currentUser)
    : IRequestHandler<ListLoanApplicationsQuery, Result<IReadOnlyList<LoanApplicationListItem>>>
{
    public async Task<Result<IReadOnlyList<LoanApplicationListItem>>> Handle(
        ListLoanApplicationsQuery request,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Applications.AsNoTracking().AsQueryable();

        if (request.Status is not null) query = query.Where(a => a.Status == request.Status);

        var branchFilter = currentUser.IsInRole(
            BankOpsRoles.Admin, BankOpsRoles.ComplianceOfficer, BankOpsRoles.BackOffice)
            ? request.BranchId
            : currentUser.BranchId ?? request.BranchId;

        if (branchFilter is not null) query = query.Where(a => a.BranchId == branchFilter);

        var applications = await query
            .OrderByDescending(a => a.UpdatedAtUtc)
            .Take(Math.Clamp(request.Take, 1, 300))
            .ToListAsync(cancellationToken);

        var items = applications.Select(a => new LoanApplicationListItem(
            a.Id, a.ApplicationNumber, a.CustomerName, a.RequestedAmount, a.Currency, a.TermMonths,
            a.MonthlyInstallment, a.Status, a.RiskScore, a.RiskGrade, a.BranchId, a.LoanOfficerId,
            a.CreatedAtUtc, a.UpdatedAtUtc, LoanStateMachine.NextStates(a.Status))).ToList();

        return Result.Success<IReadOnlyList<LoanApplicationListItem>>(items);
    }
}

public sealed record LoanApplicationDetail(
    Guid ApplicationId,
    string ApplicationNumber,
    string CustomerName,
    string CustomerNationalId,
    decimal RequestedAmount,
    string Currency,
    int TermMonths,
    decimal AnnualInterestRatePercent,
    decimal MonthlyIncome,
    decimal ExistingMonthlyDebt,
    decimal MonthlyInstallment,
    decimal TotalRepayment,
    string Purpose,
    LoanApplicationStatus Status,
    int? RiskScore,
    string? RiskGrade,
    string? ScoringStrategy,
    decimal? DebtToIncomeRatio,
    IReadOnlyList<string> ScoringReasons,
    Guid? ApprovalRequestId,
    string? DecisionReason,
    Guid? DisbursementAccountId,
    Guid? LedgerTransactionId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DisbursedAtUtc,
    IReadOnlyList<LoanApplicationStatus> AvailableTransitions);

public sealed record GetLoanApplicationQuery(Guid ApplicationId) : IRequest<Result<LoanApplicationDetail>>;

internal sealed class GetLoanApplicationQueryHandler(LoanDbContext dbContext)
    : IRequestHandler<GetLoanApplicationQuery, Result<LoanApplicationDetail>>
{
    public async Task<Result<LoanApplicationDetail>> Handle(
        GetLoanApplicationQuery request,
        CancellationToken cancellationToken)
    {
        var a = await dbContext.Applications
            .AsNoTracking()
            .FirstOrDefaultAsync(x => x.Id == request.ApplicationId, cancellationToken);

        if (a is null)
            return Result.Failure<LoanApplicationDetail>(Error.NotFound("loan.not_found", "Kredi başvurusu bulunamadı."));

        var reasons = string.IsNullOrWhiteSpace(a.ScoringReasonsJson)
            ? []
            : BankOpsJson.Deserialize<List<string>>(a.ScoringReasonsJson) ?? [];

        return Result.Success(new LoanApplicationDetail(
            a.Id, a.ApplicationNumber, a.CustomerName, a.CustomerNationalId, a.RequestedAmount, a.Currency,
            a.TermMonths, a.AnnualInterestRatePercent, a.MonthlyIncome, a.ExistingMonthlyDebt,
            a.MonthlyInstallment, a.TotalRepayment, a.Purpose, a.Status, a.RiskScore, a.RiskGrade,
            a.ScoringStrategy, a.DebtToIncomeRatio, reasons, a.ApprovalRequestId, a.DecisionReason,
            a.DisbursementAccountId, a.LedgerTransactionId, a.CreatedAtUtc, a.DisbursedAtUtc,
            LoanStateMachine.NextStates(a.Status)));
    }
}
