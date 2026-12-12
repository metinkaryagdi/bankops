using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Modules.Ledger.Infrastructure.Documents;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using Marten;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Application.Transactions;

/// <summary>
/// Onaylanan ters kaydi deftere isler.
/// <para>
/// Orijinal yevmiye kaydinin TUM bacaklari ters yonde uretilir: musteri bacagi
/// <c>TransactionReversed</c>, GL bacaklari <c>GeneralLedgerPosted</c> olur. Denge invariant'i
/// yine <see cref="DoubleEntryBookkeeper.ForReversal"/> -> <c>JournalEntry.Create</c>
/// yolundan gecer; "ters cevirdim, nasilsa dengelidir" varsayimi yapilmaz.
/// </para>
/// </summary>
internal sealed class ReversalApprovalGrantedHandler(
    LedgerWorkspace workspace,
    IDocumentSession session,
    IClock clock,
    IEventBus eventBus,
    ILogger<ReversalApprovalGrantedHandler> logger)
    : INotificationHandler<ApprovalGrantedIntegrationEvent>
{
    public async Task Handle(ApprovalGrantedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        if (notification.RequestType != ApprovalRequestTypes.TransactionReversal) return;

        var payload = BankOpsJson.Deserialize<PendingReversalPayload>(notification.PayloadJson);
        if (payload is null)
        {
            logger.LogError("Ters kayıt payload'i çözülemedi: {ApprovalRequestId}", notification.ApprovalRequestId);
            return;
        }

        // "En az bir kez" teslim: ayni onay iki kez gelirse ikinci kez ters kayit atilmaz.
        var settlementRequestId = $"{payload.RequestId}:reversed";
        if (await workspace.FindProcessedAsync(settlementRequestId, cancellationToken) is not null)
        {
            logger.LogInformation(
                "Ters kayıt {ReversalTransactionId} zaten işlenmiş, atlanıyor.", payload.ReversalTransactionId);
            return;
        }

        var original = await session.LoadAsync<JournalEntryRecord>(payload.OriginalTransactionId, cancellationToken);
        if (original is null)
        {
            logger.LogError("Ters kaydı alınacak yevmiye bulunamadı: {TransactionId}", payload.OriginalTransactionId);
            return;
        }

        var now = clock.UtcNow;

        var journal = DoubleEntryBookkeeper.ForReversal(
            payload.ReversalTransactionId,
            original.Postings
                .Select(p => new Posting(p.AccountId, p.AccountNumber, p.Direction, p.Amount, original.Currency))
                .ToList(),
            $"Ters kayıt ({payload.OriginalTransactionId}): {payload.Reason}",
            now);

        if (journal.IsFailure)
        {
            logger.LogError("Ters kayıt yevmiyesi oluşturulamadı: {Error}", journal.Error);
            return;
        }

        var movements = new List<MoneyMovementRecordedIntegrationEvent>();

        foreach (var posting in journal.Value.Postings)
        {
            var accountResult = await workspace.LoadAsync(posting.AccountId, cancellationToken);
            if (accountResult.IsFailure)
            {
                logger.LogError("Ters kayıt bacağı yüklenemedi: {AccountId}", posting.AccountId);
                return;
            }

            var account = accountResult.Value;

            if (account.Kind.IsGeneralLedger())
            {
                var glLeg = account.PostGeneralLedgerLeg(
                    payload.ReversalTransactionId, settlementRequestId,
                    posting.Direction, posting.Amount, posting.Currency,
                    $"Ters kayıt karşı bacağı ({payload.OriginalTransactionId})",
                    new AccountRef(payload.CustomerAccountId, payload.CustomerAccountNumber),
                    payload.InitiatedByUserId, now);

                if (glLeg.IsFailure)
                {
                    logger.LogError("Ters kayıt GL bacağı üretilemedi: {Error}", glLeg.Error);
                    return;
                }

                workspace.Append(account, glLeg.Value);
                account.Apply(glLeg.Value);
                continue;
            }

            // Musteri bacagi: yon ve tutar aggregate'in KENDI gecmisinden dogrulanir.
            var reversed = account.ReverseMovement(
                payload.ReversalTransactionId, settlementRequestId, payload.OriginalTransactionId,
                payload.Reason, notification.ApprovalRequestId, notification.CheckerUserId, now);

            if (reversed.IsFailure)
            {
                // Onaydan sonra kosullar degismis olabilir (bakiye harcandi, hesap kapandi).
                logger.LogError(
                    "Onaylanan ters kayıt uygulanamadı: {ErrorCode} - {ErrorMessage}",
                    reversed.Error.Code, reversed.Error.Message);
                return;
            }

            workspace.Append(account, reversed.Value);
            account.Apply(reversed.Value);

            movements.Add(new MoneyMovementRecordedIntegrationEvent(
                account.Id, account.AccountNumber, payload.ReversalTransactionId,
                posting.Direction == PostingDirection.Debit ? MovementDirection.Debit : MovementDirection.Credit,
                MovementType.Reversal, posting.Amount, account.Currency, account.Balance,
                null, $"Ters kayıt: {payload.OriginalTransactionId}",
                account.BranchId, notification.CheckerUserId, now));
        }

        workspace.RecordJournal(
            journal.Value, MovementType.Reversal, payload.BranchId, notification.CheckerUserId);

        workspace.RegisterProcessed(
            settlementRequestId, nameof(ApprovalGrantedIntegrationEvent), payload.ReversalTransactionId,
            payload.CustomerAccountId,
            $"Ters kayıt onaylandı ve işlendi (checker: {notification.CheckerUserId})");

        await eventBus.PublishAsync(movements, cancellationToken);
        await workspace.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Ters kayıt işlendi. Orijinal={OriginalTransactionId}, Ters={ReversalTransactionId}, Tutar={Amount}",
            payload.OriginalTransactionId, payload.ReversalTransactionId, payload.Amount);
    }
}

/// <summary>
/// Ters kayit reddedildi ya da geri cekildi. Defter tarafinda BLOKE OLMADIGI icin
/// geri alinacak bir sey yoktur — yalnizca kayit dusulur.
/// </summary>
internal sealed class ReversalApprovalDeclinedHandler(ILogger<ReversalApprovalDeclinedHandler> logger)
    : INotificationHandler<ApprovalRejectedIntegrationEvent>,
      INotificationHandler<ApprovalCancelledIntegrationEvent>
{
    public Task Handle(ApprovalRejectedIntegrationEvent notification, CancellationToken cancellationToken) =>
        LogDeclineAsync(notification.RequestType, notification.PayloadJson, "reddedildi");

    public Task Handle(ApprovalCancelledIntegrationEvent notification, CancellationToken cancellationToken) =>
        LogDeclineAsync(notification.RequestType, notification.PayloadJson, "geri çekildi");

    private Task LogDeclineAsync(string requestType, string payloadJson, string outcome)
    {
        if (requestType != ApprovalRequestTypes.TransactionReversal) return Task.CompletedTask;

        var payload = BankOpsJson.Deserialize<PendingReversalPayload>(payloadJson);
        if (payload is null) return Task.CompletedTask;

        logger.LogInformation(
            "Ters kayıt talebi {Outcome}. Orijinal işlem {OriginalTransactionId} değişmeden kaldı.",
            outcome, payload.OriginalTransactionId);

        return Task.CompletedTask;
    }
}
