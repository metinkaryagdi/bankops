using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Shared.Contracts.Loan;

public enum LoanApplicationStatus
{
    Draft = 0,
    UnderReview = 1,
    RiskScored = 2,
    PendingApproval = 3,
    Approved = 4,
    Rejected = 5,
    Disbursed = 6
}

public sealed record LoanApplicationSubmittedIntegrationEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    string CustomerName,
    decimal RequestedAmount,
    string Currency,
    int TermMonths,
    Guid BranchId,
    Guid LoanOfficerId) : IntegrationEvent(BankOpsModules.Loan);

public sealed record LoanRiskScoredIntegrationEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    int RiskScore,
    string RiskGrade,
    string ScoringStrategy,
    IReadOnlyList<string> Reasons) : IntegrationEvent(BankOpsModules.Loan);

public sealed record LoanApplicationDecidedIntegrationEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    LoanApplicationStatus Status,
    Guid? DecidedByUserId,
    string? Reason) : IntegrationEvent(BankOpsModules.Loan);

public sealed record LoanDisbursedIntegrationEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    Guid TargetAccountId,
    decimal Amount,
    string Currency,
    Guid LedgerTransactionId,
    Guid DisbursedByUserId) : IntegrationEvent(BankOpsModules.Loan);
