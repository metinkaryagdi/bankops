using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Modules.Loan.Domain.Events;

public sealed record LoanApplicationSubmittedDomainEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    string CustomerName,
    decimal RequestedAmount,
    string Currency,
    int TermMonths,
    Guid BranchId,
    Guid LoanOfficerId) : DomainEvent;

public sealed record LoanRiskScoredDomainEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    int RiskScore,
    string RiskGrade,
    string Strategy,
    IReadOnlyList<string> Reasons) : DomainEvent;

public sealed record LoanApplicationDecidedDomainEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    LoanApplicationStatus Status,
    Guid? DecidedByUserId,
    string? Reason) : DomainEvent;

public sealed record LoanDisbursedDomainEvent(
    Guid ApplicationId,
    string ApplicationNumber,
    Guid TargetAccountId,
    decimal Amount,
    string Currency,
    Guid LedgerTransactionId,
    Guid DisbursedByUserId) : DomainEvent;
