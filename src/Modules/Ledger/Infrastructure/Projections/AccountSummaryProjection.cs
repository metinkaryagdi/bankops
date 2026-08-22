using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Events;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using JasperFx.Events;
using Marten.Events.Aggregation;

namespace BankOps.Modules.Ledger.Infrastructure.Projections;

/// <summary>
/// Hesap ozeti okuma modeli. <b>Inline</b> calisir: event append ile ayni PostgreSQL
/// transaction'inda guncellenir, dolayisiyla "okudugunu yaz" tutarsizligi olusmaz.
/// <para>
/// KARAR NOTU: Async (eventual) projeksiyon daha olceklenebilirdi; ancak gise operasyonunda
/// "para yatirdim ama bakiye eski gorunuyor" kabul edilemez. Bilincli olarak tutarlilik
/// olceklenebilirlige tercih edildi. Mutabakat raporu ise async calisabilir.
/// </para>
/// </summary>
/// <remarks>
/// <c>partial</c> ZORUNLUDUR: Marten 9, konvansiyonel <c>Create</c>/<c>Apply</c> metotlarini
/// calisma aninda yansimayla degil, DERLEME ANINDA kaynak uretecle baglar (JasperFx.Events
/// SourceGenerator). Uretilen dispatcher bu sinifin partial parcasi olarak eklenir.
/// </remarks>
public sealed partial class AccountSummaryProjection : SingleStreamProjection<AccountSummary, Guid>
{
    public static AccountSummary Create(IEvent<AccountOpened> e) => new()
    {
        Id = e.Data.AccountId,
        AccountNumber = e.Data.AccountNumber,
        OwnerName = e.Data.OwnerName,
        Kind = e.Data.Kind,
        Currency = e.Data.Currency,
        BranchId = e.Data.BranchId,
        GlCode = e.Data.GlCode,
        AnnualInterestRatePercent = e.Data.AnnualInterestRatePercent,
        OpenedAtUtc = e.Data.OccurredAtUtc,
        LastActivityAtUtc = e.Data.OccurredAtUtc,
        Status = AccountStatus.Active,
        Balance = 0m,
        HeldAmount = 0m,
        MovementCount = 0,
        Version = e.Version
    };

    public void Apply(IEvent<FundsDeposited> e, AccountSummary view) =>
        ApplyMovement(view, e, PostingDirection.Credit, e.Data.Amount);

    public void Apply(IEvent<FundsWithdrawn> e, AccountSummary view) =>
        ApplyMovement(view, e, PostingDirection.Debit, e.Data.Amount);

    public void Apply(IEvent<TransferInitiated> e, AccountSummary view)
    {
        ApplyMovement(view, e, PostingDirection.Debit, e.Data.Amount);
        if (view.HeldAmount >= e.Data.Amount) view.HeldAmount -= e.Data.Amount;
    }

    public void Apply(IEvent<TransferCompleted> e, AccountSummary view) =>
        ApplyMovement(view, e, PostingDirection.Credit, e.Data.Amount);

    public void Apply(IEvent<ExternalCreditPosted> e, AccountSummary view) =>
        ApplyMovement(view, e, PostingDirection.Credit, e.Data.Amount);

    public void Apply(IEvent<GeneralLedgerPosted> e, AccountSummary view) =>
        ApplyMovement(
            view, e,
            e.Data.Side == PostingSide.Debit ? PostingDirection.Debit : PostingDirection.Credit,
            e.Data.Amount);

    /// <summary>Ters kayit da bir para hareketidir: bakiyeye uygulanir ve ekstrede gorunur.</summary>
    public void Apply(IEvent<TransactionReversed> e, AccountSummary view) =>
        ApplyMovement(
            view, e,
            e.Data.Side == PostingSide.Debit ? PostingDirection.Debit : PostingDirection.Credit,
            e.Data.Amount);

    public void Apply(IEvent<InterestAccrued> e, AccountSummary view)
    {
        ApplyMovement(view, e, PostingDirection.Credit, e.Data.Amount);
        view.LastInterestAccrualDate = e.Data.ForBusinessDate;
    }

    public void Apply(IEvent<TransferHeldForApproval> e, AccountSummary view)
    {
        view.HeldAmount += e.Data.Amount;
        Touch(view, e);
    }

    public void Apply(IEvent<TransferRejected> e, AccountSummary view)
    {
        view.HeldAmount = Math.Max(0m, view.HeldAmount - e.Data.Amount);
        Touch(view, e);
    }

    public void Apply(IEvent<AccountFrozen> e, AccountSummary view)
    {
        view.Status = AccountStatus.Frozen;
        view.FreezeReason = e.Data.Reason;
        Touch(view, e);
    }

    public void Apply(IEvent<AccountUnfrozen> e, AccountSummary view)
    {
        view.Status = AccountStatus.Active;
        view.FreezeReason = null;
        Touch(view, e);
    }

    public void Apply(IEvent<AccountClosed> e, AccountSummary view)
    {
        view.Status = AccountStatus.Closed;
        Touch(view, e);
    }

    private static void ApplyMovement<T>(AccountSummary view, IEvent<T> e, PostingDirection direction, decimal amount)
        where T : class
    {
        view.Balance += view.Kind.BalanceImpact(direction, amount);
        view.MovementCount++;
        Touch(view, e);
    }

    private static void Touch<T>(AccountSummary view, IEvent<T> e) where T : class
    {
        view.LastActivityAtUtc = e.Timestamp;
        view.Version = e.Version;
    }
}
