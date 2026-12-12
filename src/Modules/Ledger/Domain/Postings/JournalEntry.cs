using BankOps.Shared.Kernel.Exceptions;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Ledger.Domain.Postings;

public enum PostingDirection
{
    /// <summary>Borc. Aktif/gider hesaplarinda bakiyeyi ARTIRIR, pasif/gelir hesaplarinda AZALTIR.</summary>
    Debit = 0,

    /// <summary>Alacak. Pasif/gelir hesaplarinda bakiyeyi ARTIRIR, aktif/gider hesaplarinda AZALTIR.</summary>
    Credit = 1
}

/// <summary>Tek bir hesaba dusen kayit bacagi. Tutar HER ZAMAN pozitiftir; yon ayri tasinir.</summary>
public sealed record Posting(Guid AccountId, string AccountNumber, PostingDirection Direction, decimal Amount, string Currency)
{
    public decimal SignedAmount => Direction == PostingDirection.Debit ? Amount : -Amount;
}

/// <summary>
/// Yevmiye kaydi — CIFT TARAFLI KAYIT INVARIANT'ININ TEK SAHIBI.
/// <para>
/// Degismez kural: <c>Σ borc = Σ alacak</c>, yani isaretli tutarlarin toplami daima 0.
/// Bu tip disarida <c>new</c>'lenemez; tek giris noktasi <see cref="Create"/>.
/// Dengesiz bir kayit uretilemedigi icin defter yapisal olarak dengede kalir.
/// </para>
/// </summary>
public sealed class JournalEntry
{
    public const int MinimumPostings = 2;

    private JournalEntry(
        Guid transactionId,
        string reference,
        string currency,
        DateTimeOffset occurredAtUtc,
        IReadOnlyList<Posting> postings)
    {
        TransactionId = transactionId;
        Reference = reference;
        Currency = currency;
        OccurredAtUtc = occurredAtUtc;
        Postings = postings;
    }

    public Guid TransactionId { get; }

    public string Reference { get; }

    public string Currency { get; }

    public DateTimeOffset OccurredAtUtc { get; }

    public IReadOnlyList<Posting> Postings { get; }

    public decimal TotalDebits => Postings.Where(p => p.Direction == PostingDirection.Debit).Sum(p => p.Amount);

    public decimal TotalCredits => Postings.Where(p => p.Direction == PostingDirection.Credit).Sum(p => p.Amount);

    public decimal SignedSum => Postings.Sum(p => p.SignedAmount);

    public bool IsBalanced => SignedSum == 0m && TotalDebits == TotalCredits;

    public static Result<JournalEntry> Create(
        Guid transactionId,
        string reference,
        DateTimeOffset occurredAtUtc,
        IReadOnlyList<Posting> postings)
    {
        if (postings.Count < MinimumPostings)
        {
            return Result.Failure<JournalEntry>(Error.Rule(
                "ledger.journal.too_few_postings",
                $"Bir yevmiye kaydı en az {MinimumPostings} bacak içermelidir."));
        }

        if (postings.Any(p => p.Amount <= 0m))
        {
            return Result.Failure<JournalEntry>(Error.Rule(
                "ledger.journal.non_positive_amount",
                "Kayıt bacaklarının tutarı sıfırdan büyük olmalıdır; yön Debit/Credit ile ifade edilir."));
        }

        var currencies = postings.Select(p => p.Currency).Distinct(StringComparer.Ordinal).ToList();
        if (currencies.Count > 1)
        {
            return Result.Failure<JournalEntry>(Error.Rule(
                "ledger.journal.mixed_currency",
                $"Tek yevmiye kaydında birden fazla para birimi olamaz: {string.Join(", ", currencies)}."));
        }

        var totalDebits = postings.Where(p => p.Direction == PostingDirection.Debit).Sum(p => p.Amount);
        var totalCredits = postings.Where(p => p.Direction == PostingDirection.Credit).Sum(p => p.Amount);

        if (totalDebits != totalCredits)
        {
            return Result.Failure<JournalEntry>(Error.Rule(
                "ledger.journal.unbalanced",
                $"Çift taraflı kayıt dengesiz: borç {totalDebits:F2} != alacak {totalCredits:F2}."));
        }

        if (totalDebits == 0m)
        {
            return Result.Failure<JournalEntry>(Error.Rule(
                "ledger.journal.zero_entry",
                "Sıfır tutarlı yevmiye kaydı anlamsızdır."));
        }

        return Result.Success(new JournalEntry(transactionId, reference, currencies[0], occurredAtUtc, postings));
    }

    /// <summary>
    /// Kalicilastirma oncesi son savunma hatti. Buraya dusmek KOD HATASIDIR:
    /// dengesiz kayit <see cref="Create"/> tarafindan zaten reddedilmis olmaliydi.
    /// </summary>
    public void EnsureBalanced()
    {
        DomainGuard.Against(
            !IsBalanced,
            "ledger.journal.invariant_violated",
            $"Yevmiye {TransactionId} dengesiz: borç {TotalDebits:F2}, alacak {TotalCredits:F2}.");
    }
}
