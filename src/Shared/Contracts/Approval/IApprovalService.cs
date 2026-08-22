using BankOps.Shared.Kernel.Results;

namespace BankOps.Shared.Contracts.Approval;

/// <summary>
/// Domain-agnostik maker-checker motoru. Ledger, Loan ve Compliance bu motoru
/// "consumer" olarak kullanir; motor bu modullerin domain'ini BILMEZ —
/// sadece <see cref="ApprovalSubmission"/> icindeki serilestirilmis payload'i tasir.
/// </summary>
public interface IApprovalService
{
    /// <summary>
    /// Islemi onay motoruna sunar. Esik altindaysa <see cref="ApprovalOutcome.AutoApproved"/>
    /// doner ve cagiran islemi hemen tamamlayabilir.
    /// <para>
    /// ONEMLI: Bu cagri HICBIR SEY YAZMAZ — talebi yalnizca kuyruklar. Yazim, cagiran modulun
    /// kendi <c>SaveChanges</c>/<c>CommitAsync</c> islemiyle AYNI transaction'da gerceklesir.
    /// Cagiran modul once kendi durumunu kurmali, sonra commit etmelidir; boylece
    /// "onay talebi var ama karsiligi olan kayit yok" durumu olusamaz.
    /// </para>
    /// </summary>
    Task<Result<ApprovalRoutingResult>> SubmitAsync(
        ApprovalSubmission submission,
        CancellationToken cancellationToken = default);

    Task<Result<ApprovalStatusInfo>> GetStatusAsync(
        Guid approvalRequestId,
        CancellationToken cancellationToken = default);

    /// <summary>Bir esigin hangi rolu gerektirdigini onceden sorgulamak icin (UI'da uyari gostermek gibi).</summary>
    Task<Result<ApprovalRequirementInfo>> EvaluateRequirementAsync(
        string requestType,
        decimal? amount,
        string currency,
        CancellationToken cancellationToken = default);
}

/// <summary>Onaya sunulan is. <paramref name="PayloadJson"/> motor icin opaktir.</summary>
public sealed record ApprovalSubmission(
    string RequestType,
    Guid ReferenceId,
    string Summary,
    string PayloadJson,
    Guid MakerUserId,
    string MakerRole,
    Guid? BranchId = null,
    decimal? Amount = null,
    string Currency = "TRY",
    string? IdempotencyKey = null);

public enum ApprovalOutcome
{
    /// <summary>Esik altinda — onay gerekmedi, cagiran islemi tamamlayabilir.</summary>
    AutoApproved = 0,

    /// <summary>Onay talebi olusturuldu, checker karari bekleniyor.</summary>
    PendingApproval = 1
}

public sealed record ApprovalRoutingResult(
    ApprovalOutcome Outcome,
    Guid? ApprovalRequestId,
    string? RequiredRole,
    string? MatchedRuleCode);

public enum ApprovalStatus
{
    Pending = 0,
    Approved = 1,
    Rejected = 2,
    Cancelled = 3
}

public sealed record ApprovalStatusInfo(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    ApprovalStatus Status,
    Guid MakerUserId,
    Guid? CheckerUserId,
    string RequiredRole,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc,
    string? DecisionComment);

public sealed record ApprovalRequirementInfo(
    bool ApprovalRequired,
    string? RequiredRole,
    string? MatchedRuleCode,
    decimal? Threshold);

/// <summary>
/// Onay tipleri. Consumer modul kendi tipini burada ilan eder; motor bu stringi
/// sadece kural eslestirme ve event filtreleme icin kullanir.
/// </summary>
public static class ApprovalRequestTypes
{
    public const string HighValueTransfer = "Ledger.HighValueTransfer";
    public const string AccountClosure = "Ledger.AccountClosure";

    /// <summary>Ters kayit HER ZAMAN onaya tabidir (esik 0): bir hatanin duzeltilmesi tek kisiye birakilmaz.</summary>
    public const string TransactionReversal = "Ledger.TransactionReversal";

    public const string LoanApplication = "Loan.Application";
    public const string ComplianceCaseRelease = "Compliance.CaseRelease";

    public static readonly string[] All =
    [
        HighValueTransfer, AccountClosure, TransactionReversal, LoanApplication, ComplianceCaseRelease
    ];
}
