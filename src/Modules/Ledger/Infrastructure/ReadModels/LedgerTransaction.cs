using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Infrastructure.ReadModels;

/// <summary>
/// Duz islem gecmisi satiri (hesap ekstresi). Her para hareketi event'i BIR satir uretir;
/// bir transfer IKI satir uretir (kaynakta borc, hedefte alacak) — ayni <see cref="TransactionId"/> ile.
/// <para>
/// KARAR NOTU: <c>BalanceAfter</c> (yuruyen bakiye) BU TABLODA SAKLANMAZ. Turetilebilir bir
/// veriyi iki yerde tutmak, projeksiyon ile aggregate arasinda sessiz sapma riski yaratir.
/// Ekstre sorgusu yuruyen bakiyeyi sirali hareketlerden anlik hesaplar.
/// </para>
/// </summary>
public sealed class LedgerTransaction
{
    /// <summary>Marten event kimligi — dogal olarak benzersiz ve idempotent yeniden insaya uygun.</summary>
    public Guid Id { get; set; }

    public Guid AccountId { get; set; }

    public string AccountNumber { get; set; } = string.Empty;

    /// <summary>Yevmiye kaydinin kimligi. Transferin iki bacaginda AYNIDIR.</summary>
    public Guid TransactionId { get; set; }

    public MovementDirection Direction { get; set; }

    public MovementType MovementType { get; set; }

    public decimal Amount { get; set; }

    /// <summary>Hesabin niteligine gore bakiyeye etkisi (+ artis, - azalis).</summary>
    public decimal BalanceImpact { get; set; }

    public string Currency { get; set; } = "TRY";

    public Guid? CounterpartyAccountId { get; set; }

    public string? CounterpartyDescriptor { get; set; }

    public string Reference { get; set; } = string.Empty;

    public Guid InitiatedByUserId { get; set; }

    public Guid BranchId { get; set; }

    public DateTimeOffset OccurredAtUtc { get; set; }

    /// <summary>Stream icindeki sira — ekstrenin deterministik siralanmasi icin.</summary>
    public long StreamVersion { get; set; }
}
