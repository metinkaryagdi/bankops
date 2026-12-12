using BankOps.Modules.Compliance.Domain.Events;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Compliance.Domain;

/// <summary>
/// Suphe kaydi (inceleme dosyasi). Uyum uzmaninin kuyrugundaki is birimi.
/// Kapatma (Cleared) karari maker-checker onayina tabidir; serbest birakma tek kisinin
/// insiyatifinde olmamalidir.
/// </summary>
public sealed class SuspiciousActivityCase : AggregateRoot<Guid>
{
    private SuspiciousActivityCase() { }

    private SuspiciousActivityCase(
        Guid id,
        string caseNumber,
        Guid accountId,
        string accountNumber,
        Guid? transactionId,
        string ruleCode,
        string ruleName,
        RiskSeverity severity,
        string description,
        decimal? amount,
        string currency,
        Guid branchId,
        DateTimeOffset createdAtUtc) : base(id)
    {
        CaseNumber = caseNumber;
        AccountId = accountId;
        AccountNumber = accountNumber;
        TransactionId = transactionId;
        RuleCode = ruleCode;
        RuleName = ruleName;
        Severity = severity;
        Description = description;
        Amount = amount;
        Currency = currency;
        BranchId = branchId;
        CreatedAtUtc = createdAtUtc;
        Status = ComplianceCaseStatus.Open;
    }

    public string CaseNumber { get; private set; } = null!;

    public Guid AccountId { get; private set; }

    public string AccountNumber { get; private set; } = null!;

    public Guid? TransactionId { get; private set; }

    public string RuleCode { get; private set; } = null!;

    public string RuleName { get; private set; } = null!;

    public RiskSeverity Severity { get; private set; }

    public string Description { get; private set; } = null!;

    public decimal? Amount { get; private set; }

    public string Currency { get; private set; } = Money.DefaultCurrency;

    public Guid BranchId { get; private set; }

    public ComplianceCaseStatus Status { get; private set; }

    public Guid? AssignedToUserId { get; private set; }

    public Guid? DecidedByUserId { get; private set; }

    public string? ReviewNotes { get; private set; }

    public Guid? ReleaseApprovalRequestId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? UpdatedAtUtc { get; private set; }

    public bool IsOpen => Status is ComplianceCaseStatus.Open or ComplianceCaseStatus.UnderReview
        or ComplianceCaseStatus.PendingRelease;

    public static SuspiciousActivityCase Open(
        string caseNumber,
        Guid accountId,
        string accountNumber,
        Guid? transactionId,
        string ruleCode,
        string ruleName,
        RiskSeverity severity,
        string description,
        decimal? amount,
        string currency,
        Guid branchId,
        DateTimeOffset nowUtc)
    {
        var @case = new SuspiciousActivityCase(
            Guid.NewGuid(), caseNumber, accountId, accountNumber, transactionId, ruleCode, ruleName,
            severity, description, amount, currency, branchId, nowUtc);

        @case.Raise(new SuspiciousActivityDetectedDomainEvent(
            @case.Id, caseNumber, accountId, accountNumber, transactionId, ruleCode, ruleName,
            severity, description, amount, currency, branchId));

        return @case;
    }

    public Result AssignToReviewer(Guid reviewerUserId, DateTimeOffset nowUtc)
    {
        if (Status != ComplianceCaseStatus.Open)
        {
            return Result.Failure(Error.Conflict(
                "compliance.case.not_open", $"Yalnızca açık kayıtlar incelemeye alınabilir (mevcut: {Status})."));
        }

        Status = ComplianceCaseStatus.UnderReview;
        AssignedToUserId = reviewerUserId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    /// <summary>Kapatma onaya sunuldu; karar gelene kadar kayit acik kalir.</summary>
    public Result RequestRelease(Guid approvalRequestId, string notes, DateTimeOffset nowUtc)
    {
        if (Status is not (ComplianceCaseStatus.Open or ComplianceCaseStatus.UnderReview))
        {
            return Result.Failure(Error.Conflict(
                "compliance.case.not_reviewable", $"Bu kayıt serbest bırakma için uygun değil (mevcut: {Status})."));
        }

        if (string.IsNullOrWhiteSpace(notes))
            return Result.Failure(Error.Validation("compliance.case.notes_required", "İnceleme notu zorunludur."));

        Status = ComplianceCaseStatus.PendingRelease;
        ReleaseApprovalRequestId = approvalRequestId;
        ReviewNotes = notes;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result Clear(Guid decidedByUserId, string? notes, DateTimeOffset nowUtc)
    {
        if (!IsOpen)
        {
            return Result.Failure(Error.Conflict(
                "compliance.case.already_closed", $"Kayıt zaten sonuçlanmış: {Status}."));
        }

        Status = ComplianceCaseStatus.Cleared;
        DecidedByUserId = decidedByUserId;
        if (!string.IsNullOrWhiteSpace(notes)) ReviewNotes = notes;
        UpdatedAtUtc = nowUtc;

        Raise(new ComplianceCaseDecidedDomainEvent(
            Id, CaseNumber, AccountId, ComplianceCaseStatus.Cleared, decidedByUserId, ReviewNotes));

        return Result.Success();
    }

    /// <summary>Yukselt: hesap bloke edilir. Bu karar tek uyum uzmaninin yetkisindedir —
    /// riski BUYUTEN yonde bir aksiyon oldugu icin dort goz kurali aranmaz.</summary>
    public Result Escalate(Guid decidedByUserId, string notes, DateTimeOffset nowUtc)
    {
        if (!IsOpen)
        {
            return Result.Failure(Error.Conflict(
                "compliance.case.already_closed", $"Kayıt zaten sonuçlanmış: {Status}."));
        }

        if (string.IsNullOrWhiteSpace(notes))
            return Result.Failure(Error.Validation("compliance.case.notes_required", "Yükseltme gerekçesi zorunludur."));

        Status = ComplianceCaseStatus.Escalated;
        DecidedByUserId = decidedByUserId;
        ReviewNotes = notes;
        UpdatedAtUtc = nowUtc;

        Raise(new ComplianceCaseDecidedDomainEvent(
            Id, CaseNumber, AccountId, ComplianceCaseStatus.Escalated, decidedByUserId, notes));

        return Result.Success();
    }

    /// <summary>Serbest birakma onayi reddedildiyse kayit incelemeye geri doner.</summary>
    public Result ReturnToReview(string reason, DateTimeOffset nowUtc)
    {
        if (Status != ComplianceCaseStatus.PendingRelease) return Result.Success();

        Status = ComplianceCaseStatus.UnderReview;
        ReviewNotes = $"{ReviewNotes}\n[Onay reddedildi] {reason}";
        ReleaseApprovalRequestId = null;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }
}
