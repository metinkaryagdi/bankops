using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Primitives;

namespace BankOps.Modules.Compliance.Domain;

/// <summary>
/// Compliance'in KENDI islem kaydi.
/// <para>
/// KARAR NOTU: Kurallar "gunluk toplam" ve "son 10 dakikadaki islem sayisi" gibi gecmise
/// bakar. Bu veri Ledger'da zaten var — ama Compliance, Ledger'in tablolarini SORGULAYAMAZ
/// (modul sinirini deler). Bunun yerine modul, dinledigi event'lerden kendi okuma modelini
/// kurar. Veri cogaltilmis olur; kazanc, iki modulun bagimsiz olarak degisebilmesidir.
/// Bu, mikroservise cikarma opsiyonunu da acik tutar.
/// </para>
/// </summary>
public sealed class TransactionObservation : Entity<Guid>
{
    private TransactionObservation() { }

    public TransactionObservation(
        Guid id,
        Guid accountId,
        string accountNumber,
        Guid transactionId,
        MovementDirection direction,
        MovementType movementType,
        decimal amount,
        string currency,
        decimal balanceAfter,
        Guid? counterpartyAccountId,
        Guid branchId,
        Guid initiatedByUserId,
        DateTimeOffset occurredAtUtc) : base(id)
    {
        AccountId = accountId;
        AccountNumber = accountNumber;
        TransactionId = transactionId;
        Direction = direction;
        MovementType = movementType;
        Amount = amount;
        Currency = currency;
        BalanceAfter = balanceAfter;
        CounterpartyAccountId = counterpartyAccountId;
        BranchId = branchId;
        InitiatedByUserId = initiatedByUserId;
        OccurredAtUtc = occurredAtUtc;
        BusinessDate = DateOnly.FromDateTime(occurredAtUtc.UtcDateTime);
    }

    public Guid AccountId { get; private set; }

    public string AccountNumber { get; private set; } = string.Empty;

    public Guid TransactionId { get; private set; }

    public MovementDirection Direction { get; private set; }

    public MovementType MovementType { get; private set; }

    public decimal Amount { get; private set; }

    public string Currency { get; private set; } = Money.DefaultCurrency;

    public decimal BalanceAfter { get; private set; }

    public Guid? CounterpartyAccountId { get; private set; }

    public Guid BranchId { get; private set; }

    public Guid InitiatedByUserId { get; private set; }

    public DateTimeOffset OccurredAtUtc { get; private set; }

    public DateOnly BusinessDate { get; private set; }

    /// <summary>Hesaptan CIKAN para. AML kurallarinin cogu cikislara bakar.</summary>
    public bool IsOutgoing => Direction == MovementDirection.Debit;
}
