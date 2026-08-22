using BankOps.Modules.Loan.Domain.Events;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Loan.Domain;

/// <summary>
/// Kredi basvurusu aggregate'i. Durum gecisleri <see cref="LoanStateMachine"/> tarafindan
/// korunur; her gecis bir domain event uretir, boylece basvurunun hikayesi audit'te izlenebilir.
/// </summary>
public sealed class LoanApplication : AggregateRoot<Guid>
{
    private LoanApplication() { }

    private LoanApplication(
        Guid id,
        string applicationNumber,
        string customerName,
        string customerNationalId,
        decimal requestedAmount,
        string currency,
        int termMonths,
        decimal annualInterestRatePercent,
        decimal monthlyIncome,
        decimal existingMonthlyDebt,
        string purpose,
        Guid branchId,
        Guid loanOfficerId,
        DateTimeOffset createdAtUtc) : base(id)
    {
        ApplicationNumber = applicationNumber;
        CustomerName = customerName;
        CustomerNationalId = customerNationalId;
        RequestedAmount = requestedAmount;
        Currency = currency;
        TermMonths = termMonths;
        AnnualInterestRatePercent = annualInterestRatePercent;
        MonthlyIncome = monthlyIncome;
        ExistingMonthlyDebt = existingMonthlyDebt;
        Purpose = purpose;
        BranchId = branchId;
        LoanOfficerId = loanOfficerId;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
        Status = LoanApplicationStatus.Draft;
    }

    public string ApplicationNumber { get; private set; } = null!;

    public string CustomerName { get; private set; } = null!;

    public string CustomerNationalId { get; private set; } = null!;

    public decimal RequestedAmount { get; private set; }

    public string Currency { get; private set; } = Money.DefaultCurrency;

    public int TermMonths { get; private set; }

    public decimal AnnualInterestRatePercent { get; private set; }

    public decimal MonthlyIncome { get; private set; }

    public decimal ExistingMonthlyDebt { get; private set; }

    public string Purpose { get; private set; } = string.Empty;

    public Guid BranchId { get; private set; }

    public Guid LoanOfficerId { get; private set; }

    public LoanApplicationStatus Status { get; private set; }

    public int? RiskScore { get; private set; }

    public string? RiskGrade { get; private set; }

    public string? ScoringStrategy { get; private set; }

    public decimal? DebtToIncomeRatio { get; private set; }

    /// <summary>Skorun gerekceleri; JSON dizi olarak saklanir (aciklanabilirlik).</summary>
    public string? ScoringReasonsJson { get; private set; }

    public Guid? ApprovalRequestId { get; private set; }

    public Guid? DecidedByUserId { get; private set; }

    public string? DecisionReason { get; private set; }

    public Guid? DisbursementAccountId { get; private set; }

    public Guid? LedgerTransactionId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset UpdatedAtUtc { get; private set; }

    public DateTimeOffset? DisbursedAtUtc { get; private set; }

    /// <summary>Anuite (esit taksit) formulu ile aylik taksit. Faiz 0 ise anapara/vade.</summary>
    public decimal MonthlyInstallment => CalculateInstallment(RequestedAmount, AnnualInterestRatePercent, TermMonths);

    public decimal TotalRepayment => decimal.Round(MonthlyInstallment * TermMonths, 2, MidpointRounding.AwayFromZero);

    public static Result<LoanApplication> Create(
        string applicationNumber,
        string customerName,
        string customerNationalId,
        decimal requestedAmount,
        string currency,
        int termMonths,
        decimal annualInterestRatePercent,
        decimal monthlyIncome,
        decimal existingMonthlyDebt,
        string purpose,
        Guid branchId,
        Guid loanOfficerId,
        DateTimeOffset nowUtc)
    {
        if (requestedAmount <= 0m)
            return Result.Failure<LoanApplication>(Error.Validation("loan.invalid_amount", "Kredi tutari sifirdan buyuk olmalidir."));

        if (termMonths is < 3 or > 120)
            return Result.Failure<LoanApplication>(Error.Validation("loan.invalid_term", "Vade 3-120 ay araliginda olmalidir."));

        if (monthlyIncome <= 0m)
            return Result.Failure<LoanApplication>(Error.Validation("loan.invalid_income", "Aylik gelir sifirdan buyuk olmalidir."));

        if (existingMonthlyDebt < 0m)
            return Result.Failure<LoanApplication>(Error.Validation("loan.invalid_debt", "Mevcut borc negatif olamaz."));

        if (annualInterestRatePercent is < 0m or > 200m)
            return Result.Failure<LoanApplication>(Error.Validation("loan.invalid_rate", "Faiz orani 0-200 araliginda olmalidir."));

        return Result.Success(new LoanApplication(
            Guid.NewGuid(), applicationNumber, customerName.Trim(), customerNationalId.Trim(),
            requestedAmount, currency.ToUpperInvariant(), termMonths, annualInterestRatePercent,
            monthlyIncome, existingMonthlyDebt, purpose.Trim(), branchId, loanOfficerId, nowUtc));
    }

    public static LoanApplication Seed(
        Guid id, string applicationNumber, string customerName, string nationalId, decimal amount,
        int termMonths, decimal rate, decimal income, decimal existingDebt, string purpose,
        Guid branchId, Guid loanOfficerId, DateTimeOffset nowUtc) =>
        new(id, applicationNumber, customerName, nationalId, amount, Money.DefaultCurrency, termMonths,
            rate, income, existingDebt, purpose, branchId, loanOfficerId, nowUtc);

    public Result SubmitForReview(DateTimeOffset nowUtc)
    {
        var transition = LoanStateMachine.EnsureTransition(Status, LoanApplicationStatus.UnderReview);
        if (transition.IsFailure) return transition;

        Status = LoanApplicationStatus.UnderReview;
        UpdatedAtUtc = nowUtc;

        Raise(new LoanApplicationSubmittedDomainEvent(
            Id, ApplicationNumber, CustomerName, RequestedAmount, Currency, TermMonths, BranchId, LoanOfficerId));

        return Result.Success();
    }

    public Result ApplyRiskAssessment(RiskAssessment assessment, string reasonsJson, DateTimeOffset nowUtc)
    {
        var transition = LoanStateMachine.EnsureTransition(Status, LoanApplicationStatus.RiskScored);
        if (transition.IsFailure) return transition;

        Status = LoanApplicationStatus.RiskScored;
        RiskScore = assessment.Score;
        RiskGrade = assessment.Grade;
        ScoringStrategy = assessment.Strategy;
        DebtToIncomeRatio = assessment.DebtToIncomeRatio;
        ScoringReasonsJson = reasonsJson;
        UpdatedAtUtc = nowUtc;

        Raise(new LoanRiskScoredDomainEvent(
            Id, ApplicationNumber, assessment.Score, assessment.Grade, assessment.Strategy, assessment.Reasons));

        return Result.Success();
    }

    public Result SendToApproval(Guid approvalRequestId, DateTimeOffset nowUtc)
    {
        var transition = LoanStateMachine.EnsureTransition(Status, LoanApplicationStatus.PendingApproval);
        if (transition.IsFailure) return transition;

        Status = LoanApplicationStatus.PendingApproval;
        ApprovalRequestId = approvalRequestId;
        UpdatedAtUtc = nowUtc;
        return Result.Success();
    }

    public Result Approve(Guid? decidedByUserId, string? reason, DateTimeOffset nowUtc)
    {
        var transition = LoanStateMachine.EnsureTransition(Status, LoanApplicationStatus.Approved);
        if (transition.IsFailure) return transition;

        Status = LoanApplicationStatus.Approved;
        DecidedByUserId = decidedByUserId;
        DecisionReason = reason;
        UpdatedAtUtc = nowUtc;

        Raise(new LoanApplicationDecidedDomainEvent(
            Id, ApplicationNumber, LoanApplicationStatus.Approved, decidedByUserId, reason));

        return Result.Success();
    }

    public Result Reject(Guid? decidedByUserId, string reason, DateTimeOffset nowUtc)
    {
        var transition = LoanStateMachine.EnsureTransition(Status, LoanApplicationStatus.Rejected);
        if (transition.IsFailure) return transition;

        if (string.IsNullOrWhiteSpace(reason))
            return Result.Failure(Error.Validation("loan.rejection_reason_required", "Red gerekcesi zorunludur."));

        Status = LoanApplicationStatus.Rejected;
        DecidedByUserId = decidedByUserId;
        DecisionReason = reason;
        UpdatedAtUtc = nowUtc;

        Raise(new LoanApplicationDecidedDomainEvent(
            Id, ApplicationNumber, LoanApplicationStatus.Rejected, decidedByUserId, reason));

        return Result.Success();
    }

    public Result MarkDisbursed(Guid targetAccountId, Guid ledgerTransactionId, Guid disbursedByUserId, DateTimeOffset nowUtc)
    {
        var transition = LoanStateMachine.EnsureTransition(Status, LoanApplicationStatus.Disbursed);
        if (transition.IsFailure) return transition;

        Status = LoanApplicationStatus.Disbursed;
        DisbursementAccountId = targetAccountId;
        LedgerTransactionId = ledgerTransactionId;
        DisbursedAtUtc = nowUtc;
        UpdatedAtUtc = nowUtc;

        Raise(new LoanDisbursedDomainEvent(
            Id, ApplicationNumber, targetAccountId, RequestedAmount, Currency, ledgerTransactionId, disbursedByUserId));

        return Result.Success();
    }

    /// <summary>Anuite formulu: A = P * i / (1 - (1+i)^-n). Faiz 0 iken duz bolme.</summary>
    public static decimal CalculateInstallment(decimal principal, decimal annualRatePercent, int termMonths)
    {
        if (termMonths <= 0) return 0m;
        if (annualRatePercent <= 0m) return decimal.Round(principal / termMonths, 2, MidpointRounding.AwayFromZero);

        var monthlyRate = (double)(annualRatePercent / 100m / 12m);
        var factor = Math.Pow(1 + monthlyRate, -termMonths);
        var installment = (double)principal * monthlyRate / (1 - factor);

        return decimal.Round((decimal)installment, 2, MidpointRounding.AwayFromZero);
    }
}
