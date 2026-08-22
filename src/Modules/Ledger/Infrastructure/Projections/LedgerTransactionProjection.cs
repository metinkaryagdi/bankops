using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Events;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using JasperFx.Events;
using Marten.Events.Projections;

namespace BankOps.Modules.Ledger.Infrastructure.Projections;

/// <summary>
/// Duz hesap ekstresi. Her para hareketi event'i BIR satir uretir.
/// Belge kimligi olarak Marten'in event kimligi kullanilir; boylece projeksiyon
/// sifirdan yeniden insa edildiginde ayni satirlar ayni kimliklerle olusur (idempotent rebuild).
/// </summary>
/// <remarks><c>partial</c> — bkz. <see cref="AccountSummaryProjection"/>: dispatcher derleme aninda uretilir.</remarks>
public sealed partial class LedgerTransactionProjection : EventProjection
{
    public LedgerTransaction Create(IEvent<FundsDeposited> e) =>
        Row(e, e.Data, MovementType.Deposit, PostingDirection.Credit, AccountKind.CustomerCurrent,
            e.Data.CounterpartyAccountId, e.Data.CounterpartyDescriptor, e.Data.Reference, e.Data.InitiatedByUserId);

    public LedgerTransaction Create(IEvent<FundsWithdrawn> e) =>
        Row(e, e.Data, MovementType.Withdrawal, PostingDirection.Debit, AccountKind.CustomerCurrent,
            e.Data.CounterpartyAccountId, e.Data.CounterpartyDescriptor, e.Data.Reference, e.Data.InitiatedByUserId);

    public LedgerTransaction Create(IEvent<TransferInitiated> e) =>
        Row(e, e.Data, MovementType.TransferOut, PostingDirection.Debit, AccountKind.CustomerCurrent,
            e.Data.ToAccountId, e.Data.ToAccountNumber, e.Data.Reference, e.Data.InitiatedByUserId);

    public LedgerTransaction Create(IEvent<TransferCompleted> e) =>
        Row(e, e.Data, MovementType.TransferIn, PostingDirection.Credit, AccountKind.CustomerCurrent,
            e.Data.FromAccountId, e.Data.FromAccountNumber, e.Data.Reference, e.Data.InitiatedByUserId);

    public LedgerTransaction Create(IEvent<InterestAccrued> e) =>
        Row(e, e.Data, MovementType.InterestAccrual, PostingDirection.Credit, AccountKind.CustomerSavings,
            e.Data.CounterpartyAccountId, GlAccountCodes.InterestExpense,
            $"Gunluk faiz tahakkuku ({e.Data.ForBusinessDate:yyyy-MM-dd}, %{e.Data.AnnualRatePercent})",
            Guid.Empty);

    public LedgerTransaction Create(IEvent<ExternalCreditPosted> e) =>
        Row(e, e.Data, MovementType.LoanDisbursement, PostingDirection.Credit, AccountKind.CustomerCurrent,
            e.Data.CounterpartyAccountId, e.Data.SourceModule, e.Data.Reason, e.Data.InitiatedByUserId);

    /// <summary>
    /// Ters kayit ekstrede AYRI bir satir olarak gorunur — orijinal satir SILINMEZ.
    /// Denetimin gormesi gereken tam olarak budur: hata da, duzeltmesi de.
    /// </summary>
    public LedgerTransaction Create(IEvent<TransactionReversed> e)
    {
        var direction = e.Data.Side == PostingSide.Debit ? PostingDirection.Debit : PostingDirection.Credit;

        return Row(e, e.Data, MovementType.Reversal, direction, AccountKind.CustomerCurrent,
            counterpartyId: null,
            counterpartyDescriptor: $"Ters kayit: {e.Data.OriginalTransactionId}",
            reference: e.Data.Reason,
            initiatedByUserId: e.Data.ReversedByUserId);
    }

    /// <summary>Sube kasasi ve diger GL hesaplarinin ekstresi — "kasa durumu" ekrani buradan beslenir.</summary>
    public LedgerTransaction Create(IEvent<GeneralLedgerPosted> e)
    {
        var direction = e.Data.Side == PostingSide.Debit ? PostingDirection.Debit : PostingDirection.Credit;
        var movementType = direction == PostingDirection.Debit ? MovementType.Deposit : MovementType.Withdrawal;

        return Row(e, e.Data, movementType, direction, e.Data.Kind,
            e.Data.CounterpartyAccountId, e.Data.CounterpartyDescriptor, e.Data.Reason, e.Data.InitiatedByUserId);
    }

    /// <summary>
    /// Hesabin niteligi (<paramref name="accountKind"/>) event tipinden KESIN olarak bilinir:
    /// anlamsal event'ler yalnizca musteri hesaplarina duser (domain kurali),
    /// GL bacaklari ise niteligi event govdesinde tasir.
    /// </summary>
    private static LedgerTransaction Row<T>(
        IEvent<T> e,
        IMovementEvent data,
        MovementType movementType,
        PostingDirection direction,
        AccountKind accountKind,
        Guid? counterpartyId,
        string? counterpartyDescriptor,
        string reference,
        Guid initiatedByUserId) where T : class => new()
    {
        Id = e.Id,
        AccountId = data.AccountId,
        AccountNumber = data.AccountNumber,
        TransactionId = data.TransactionId,
        Direction = direction == PostingDirection.Debit ? MovementDirection.Debit : MovementDirection.Credit,
        MovementType = movementType,
        Amount = data.Amount,
        BalanceImpact = accountKind.BalanceImpact(direction, data.Amount),
        Currency = data.Currency,
        CounterpartyAccountId = counterpartyId,
        CounterpartyDescriptor = counterpartyDescriptor,
        Reference = reference,
        InitiatedByUserId = initiatedByUserId,
        BranchId = data.BranchId,
        OccurredAtUtc = data.OccurredAtUtc,
        StreamVersion = e.Version
    };
}
