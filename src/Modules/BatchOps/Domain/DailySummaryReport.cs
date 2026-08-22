using BankOps.Shared.Kernel.Primitives;

namespace BankOps.Modules.BatchOps.Domain;

/// <summary>
/// Gunluk ozet ve mutabakat raporu. Gun sonunda uretilir ve DEGISTIRILMEZ —
/// ertesi gun "dun ne olmustu" sorusunun kanitidir.
/// </summary>
public sealed class DailySummaryReport : Entity<Guid>
{
    private DailySummaryReport() { }

    public DailySummaryReport(
        Guid id,
        DateOnly businessDate,
        Guid runId,
        int journalEntryCount,
        decimal totalDebits,
        decimal totalCredits,
        bool isBalanced,
        int accountCount,
        int mismatchCount,
        int interestAccountsProcessed,
        decimal interestAccrued,
        string currency,
        string detailsJson,
        DateTimeOffset generatedAtUtc) : base(id)
    {
        BusinessDate = businessDate;
        RunId = runId;
        JournalEntryCount = journalEntryCount;
        TotalDebits = totalDebits;
        TotalCredits = totalCredits;
        IsBalanced = isBalanced;
        AccountCount = accountCount;
        MismatchCount = mismatchCount;
        InterestAccountsProcessed = interestAccountsProcessed;
        InterestAccrued = interestAccrued;
        Currency = currency;
        DetailsJson = detailsJson;
        GeneratedAtUtc = generatedAtUtc;
    }

    public DateOnly BusinessDate { get; private set; }

    public Guid RunId { get; private set; }

    public int JournalEntryCount { get; private set; }

    public decimal TotalDebits { get; private set; }

    public decimal TotalCredits { get; private set; }

    /// <summary>Gunun tum yevmiye kayitlarinda borc = alacak mi?</summary>
    public bool IsBalanced { get; private set; }

    public int AccountCount { get; private set; }

    /// <summary>Projeksiyon bakiyesi event replay ile uyusmayan hesap sayisi.</summary>
    public int MismatchCount { get; private set; }

    public int InterestAccountsProcessed { get; private set; }

    public decimal InterestAccrued { get; private set; }

    public string Currency { get; private set; } = Money.DefaultCurrency;

    public string DetailsJson { get; private set; } = "{}";

    public DateTimeOffset GeneratedAtUtc { get; private set; }

    public bool IsClean => IsBalanced && MismatchCount == 0;
}
