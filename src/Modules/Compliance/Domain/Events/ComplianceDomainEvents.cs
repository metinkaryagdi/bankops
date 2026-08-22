using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Modules.Compliance.Domain.Events;

public sealed record SuspiciousActivityDetectedDomainEvent(
    Guid CaseId,
    string CaseNumber,
    Guid AccountId,
    string AccountNumber,
    Guid? TransactionId,
    string RuleCode,
    string RuleName,
    RiskSeverity Severity,
    string Description,
    decimal? Amount,
    string Currency,
    Guid BranchId) : DomainEvent;

public sealed record ComplianceCaseDecidedDomainEvent(
    Guid CaseId,
    string CaseNumber,
    Guid AccountId,
    ComplianceCaseStatus Status,
    Guid DecidedByUserId,
    string? Notes) : DomainEvent;
