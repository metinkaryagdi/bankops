using BankOps.Shared.Kernel.Results;

namespace BankOps.Shared.Contracts.Ledger;

/// <summary>
/// Defterin disariya actigi yuzey. Diger moduller (Loan, Compliance, BatchOps) hesap
/// event stream'ine ya da projeksiyon tablosuna DOGRUDAN erisemez — sadece buradan gecer.
/// </summary>
public interface ILedgerService
{
    Task<Result<AccountSnapshot>> GetAccountAsync(Guid accountId, CancellationToken cancellationToken = default);

    Task<Result<AccountSnapshot>> GetAccountByNumberAsync(
        string accountNumber,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Dis kaynakli (baska modulden gelen) cift tarafli kayit. Ornek: kredi kullandirimi —
    /// borc: <c>GL.LOAN_DISBURSEMENT</c>, alacak: musteri hesabi.
    /// <paramref name="request"/> icindeki <c>RequestId</c> idempotency anahtaridir.
    /// </summary>
    Task<Result<PostingReceipt>> PostExternalEntryAsync(
        ExternalPostingRequest request,
        CancellationToken cancellationToken = default);

    Task<Result> FreezeAccountAsync(
        FreezeAccountRequest request,
        CancellationToken cancellationToken = default);

    Task<Result> UnfreezeAccountAsync(
        UnfreezeAccountRequest request,
        CancellationToken cancellationToken = default);

    /// <summary>Gun sonu faiz tahakkuku. BatchOps tetikler, hesaplama Ledger'da kalir.</summary>
    Task<Result<InterestAccrualSummary>> AccrueDailyInterestAsync(
        DateOnly businessDate,
        string requestId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Mutabakat: (1) tum yevmiye kayitlarinda borc = alacak mi,
    /// (2) her hesabin projeksiyon bakiyesi event replay ile ayni mi.
    /// </summary>
    Task<Result<ReconciliationReport>> RunReconciliationAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken = default);
}

public enum AccountStatus
{
    Active = 0,
    Frozen = 1,
    Closed = 2
}

/// <summary>
/// Muhasebe niteligi. Borc-nitelikli hesaplarda borc bakiyeyi ARTIRIR (aktif/gider),
/// alacak-nitelikli hesaplarda alacak bakiyeyi artirir (pasif/gelir/ozkaynak).
/// Musteri vadesiz hesabi banka icin bir YUKUMLULUKTUR (Liability).
/// </summary>
public enum AccountKind
{
    CustomerCurrent = 0,
    CustomerSavings = 1,
    GeneralLedgerAsset = 2,
    GeneralLedgerLiability = 3,
    GeneralLedgerIncome = 4,
    GeneralLedgerExpense = 5
}

public sealed record AccountSnapshot(
    Guid AccountId,
    string AccountNumber,
    string OwnerName,
    AccountKind Kind,
    string Currency,
    decimal Balance,
    decimal HeldAmount,
    decimal AvailableBalance,
    AccountStatus Status,
    Guid BranchId,
    long Version,
    DateTimeOffset OpenedAtUtc);

public sealed record ExternalPostingRequest(
    string RequestId,
    string SourceModule,
    string Reason,
    string DebitGlCode,
    Guid CreditAccountId,
    decimal Amount,
    string Currency,
    Guid InitiatedByUserId,
    string? Reference = null);

public sealed record PostingReceipt(Guid TransactionId, decimal ResultingBalance, bool WasIdempotentReplay);

public sealed record FreezeAccountRequest(
    string RequestId,
    Guid AccountId,
    string Reason,
    Guid RequestedByUserId,
    string RequestedByModule);

public sealed record UnfreezeAccountRequest(
    string RequestId,
    Guid AccountId,
    string Reason,
    Guid RequestedByUserId,
    string RequestedByModule);

public sealed record InterestAccrualSummary(
    DateOnly BusinessDate,
    int AccountsProcessed,
    decimal TotalAccrued,
    string Currency,
    bool WasIdempotentReplay);

public sealed record ReconciliationReport(
    DateOnly BusinessDate,
    int JournalEntriesChecked,
    decimal TotalDebits,
    decimal TotalCredits,
    bool IsBalanced,
    int AccountsChecked,
    IReadOnlyList<ReconciliationMismatch> Mismatches)
{
    public bool IsClean => IsBalanced && Mismatches.Count == 0;
}

public sealed record ReconciliationMismatch(
    Guid AccountId,
    string AccountNumber,
    decimal ProjectedBalance,
    decimal ReplayedBalance,
    string Description);

/// <summary>Seed edilen genel muhasebe (GL) hesap kodlari. Cift tarafli kaydin karsi bacagi.</summary>
public static class GlAccountCodes
{
    /// <summary>Sube kasasi (aktif). Nakit yatirma/cekmede karsi bacak.</summary>
    public const string BranchCash = "GL.BRANCH_CASH";

    /// <summary>Faiz gideri (gider). Mevduat faizi tahakkukunda borc bacagi.</summary>
    public const string InterestExpense = "GL.INTEREST_EXPENSE";

    /// <summary>Kredi kullandirim hesabi (aktif). Kredi disbursement'inda borc bacagi.</summary>
    public const string LoanDisbursement = "GL.LOAN_DISBURSEMENT";

    /// <summary>Gecici/suspans hesabi. Onay bekleyen transferlerde bloke tutar burada izlenir.</summary>
    public const string Suspense = "GL.SUSPENSE";

    /// <summary>
    /// Doviz cevrim komisyon geliri (gelir). Musteri kurunun referans (mid) kurdan farki
    /// buraya alacak yazilir — bkz. README "Cok para birimli + FX cevrimi".
    /// </summary>
    public const string FxSpreadIncome = "GL.FX_SPREAD_INCOME";

    public static readonly string[] All = [BranchCash, InterestExpense, LoanDisbursement, Suspense, FxSpreadIncome];
}
