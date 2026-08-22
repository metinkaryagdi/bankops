using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Infrastructure.Documents;

/// <summary>
/// Yevmiye defteri satiri. Event'ler hesap bazinda (stream) saklandigi icin
/// "bu islemin iki bacagi da yazildi mi, toplam sifir mi" sorusu tek bir stream'den
/// cevaplanamaz. Bu belge islemi BUTUN olarak kaydeder ve mutabakat raporunun
/// veri kaynagidir. Event append ile AYNI transaction'da yazilir.
/// </summary>
public sealed class JournalEntryRecord
{
    public Guid Id { get; set; }

    public string Reference { get; set; } = string.Empty;

    public string Currency { get; set; } = "TRY";

    public MovementType MovementType { get; set; }

    public DateTimeOffset OccurredAtUtc { get; set; }

    public DateOnly BusinessDate { get; set; }

    public decimal TotalDebits { get; set; }

    public decimal TotalCredits { get; set; }

    public bool IsBalanced => TotalDebits == TotalCredits;

    public Guid BranchId { get; set; }

    public Guid InitiatedByUserId { get; set; }

    public List<JournalPostingRecord> Postings { get; set; } = [];

    public static JournalEntryRecord From(
        JournalEntry entry,
        MovementType movementType,
        Guid branchId,
        Guid initiatedByUserId,
        DateOnly businessDate) => new()
    {
        Id = entry.TransactionId,
        Reference = entry.Reference,
        Currency = entry.Currency,
        MovementType = movementType,
        OccurredAtUtc = entry.OccurredAtUtc,
        BusinessDate = businessDate,
        TotalDebits = entry.TotalDebits,
        TotalCredits = entry.TotalCredits,
        BranchId = branchId,
        InitiatedByUserId = initiatedByUserId,
        Postings = entry.Postings
            .Select(p => new JournalPostingRecord
            {
                AccountId = p.AccountId,
                AccountNumber = p.AccountNumber,
                Direction = p.Direction,
                Amount = p.Amount
            })
            .ToList()
    };
}

public sealed class JournalPostingRecord
{
    public Guid AccountId { get; set; }

    public string AccountNumber { get; set; } = string.Empty;

    public PostingDirection Direction { get; set; }

    public decimal Amount { get; set; }

    public decimal SignedAmount => Direction == PostingDirection.Debit ? Amount : -Amount;
}
