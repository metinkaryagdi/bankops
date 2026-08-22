using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Infrastructure.ReadModels;

/// <summary>
/// Hesabin okuma modeli. Event'lerden INLINE projeksiyonla uretilir — yani
/// event append ile AYNI transaction icinde guncellenir, dolayisiyla "eventual" degildir.
/// <para>
/// Bu tablo bir ONBELLEKTIR, dogruluk kaynagi degil: silinip event'lerden yeniden insa edilebilir.
/// <c>GET /accounts/{id}/replay</c> ucu tam olarak bunu dogrular.
/// </para>
/// </summary>
public sealed class AccountSummary
{
    public Guid Id { get; set; }

    public string AccountNumber { get; set; } = string.Empty;

    public string OwnerName { get; set; } = string.Empty;

    public AccountKind Kind { get; set; }

    public string Currency { get; set; } = "TRY";

    public decimal Balance { get; set; }

    public decimal HeldAmount { get; set; }

    public decimal AvailableBalance => Balance - HeldAmount;

    public AccountStatus Status { get; set; }

    public Guid BranchId { get; set; }

    public string? GlCode { get; set; }

    public decimal AnnualInterestRatePercent { get; set; }

    public DateTimeOffset OpenedAtUtc { get; set; }

    public DateTimeOffset LastActivityAtUtc { get; set; }

    public DateOnly? LastInterestAccrualDate { get; set; }

    public int MovementCount { get; set; }

    /// <summary>Projeksiyonun isledigi son stream versiyonu — replay karsilastirmasinda kullanilir.</summary>
    public long Version { get; set; }

    public string? FreezeReason { get; set; }
}
