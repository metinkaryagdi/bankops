using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Shared.Contracts.Compliance;

public enum RiskSeverity
{
    Low = 0,
    Medium = 1,
    High = 2,
    Critical = 3
}

public enum ComplianceCaseStatus
{
    Open = 0,
    UnderReview = 1,
    Cleared = 2,
    Escalated = 3,
    PendingRelease = 4
}

/// <summary>
/// Compliance'in disariya actigi tek senkron yuzey: bir hesabin islem yapmasi
/// kisitlanmis mi? (Ledger, para hareketi oncesi bunu sorabilir.)
/// AML taramasinin kendisi ASENKRONDUR — Ledger event'lerini dinleyerek calisir.
/// </summary>
public interface IComplianceGateway
{
    Task<Result<AccountRestrictionInfo>> GetAccountRestrictionAsync(
        Guid accountId,
        CancellationToken cancellationToken = default);
}

public sealed record AccountRestrictionInfo(
    Guid AccountId,
    bool HasOpenCase,
    RiskSeverity? HighestSeverity,
    int OpenCaseCount);

public sealed record SuspiciousActivityDetectedIntegrationEvent(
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
    Guid BranchId) : IntegrationEvent(BankOpsModules.Compliance);

public sealed record ComplianceCaseDecidedIntegrationEvent(
    Guid CaseId,
    string CaseNumber,
    Guid AccountId,
    ComplianceCaseStatus Status,
    Guid DecidedByUserId,
    string? Notes) : IntegrationEvent(BankOpsModules.Compliance);
