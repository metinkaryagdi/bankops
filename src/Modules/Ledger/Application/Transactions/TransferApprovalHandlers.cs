using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Application.Transactions;

/// <summary>
/// Onay motorundan gelen karari defter tarafinda uygular.
/// <para>
/// Ledger, Approval modulunu TANIMAZ; sadece <c>BankOps.Shared.Contracts</c> icindeki
/// integration event'i dinler ve <c>RequestType</c>'a gore kendi isini yapar.
/// Yeni bir onay tuketicisi eklemek Approval modulunde HICBIR degisiklik gerektirmez.
/// </para>
/// </summary>
internal sealed class TransferApprovalGrantedHandler(
    LedgerWorkspace workspace,
    IClock clock,
    IEventBus eventBus,
    ILogger<TransferApprovalGrantedHandler> logger)
    : INotificationHandler<ApprovalGrantedIntegrationEvent>
{
    public async Task Handle(ApprovalGrantedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        if (notification.RequestType != ApprovalRequestTypes.HighValueTransfer) return;

        var payload = BankOpsJson.Deserialize<PendingTransferPayload>(notification.PayloadJson);
        if (payload is null)
        {
            logger.LogError("Onaylanan transferin payload'i çözülemedi: {ApprovalRequestId}", notification.ApprovalRequestId);
            return;
        }

        // Onay kararinin iki kez islenmesini engelle (event yeniden teslim edilirse).
        var settlementRequestId = $"{payload.RequestId}:approved";
        if (await workspace.FindProcessedAsync(settlementRequestId, cancellationToken) is not null)
        {
            logger.LogInformation("Transfer {TransactionId} zaten mutabakatlanmış, atlanıyor.", payload.TransactionId);
            return;
        }

        var sourceResult = await workspace.LoadAsync(payload.FromAccountId, cancellationToken);
        var destinationResult = await workspace.LoadAsync(payload.ToAccountId, cancellationToken);

        if (sourceResult.IsFailure || destinationResult.IsFailure)
        {
            logger.LogError("Onaylanan transferin hesapları yüklenemedi: {TransactionId}", payload.TransactionId);
            return;
        }

        var source = sourceResult.Value;
        var destination = destinationResult.Value;
        var now = clock.UtcNow;

        var journal = DoubleEntryBookkeeper.ForTransfer(
            payload.TransactionId, source.Ref, destination.Ref, payload.Amount, payload.Currency, payload.Reference, now);
        if (journal.IsFailure)
        {
            logger.LogError("Yevmiye kaydı oluşturulamadı: {Error}", journal.Error);
            return;
        }

        var debitLeg = source.ReleaseHeldTransfer(
            payload.TransactionId, payload.RequestId, destination.Ref, payload.Amount,
            payload.Reference, payload.InitiatedByUserId, now);
        if (debitLeg.IsFailure)
        {
            logger.LogError("Bloke transfer serbest bırakılamadı: {Error}", debitLeg.Error);
            return;
        }

        var creditLeg = destination.ReceiveTransfer(
            payload.TransactionId, payload.RequestId, source.Ref, payload.Amount, payload.Currency,
            payload.Reference, payload.InitiatedByUserId, now);
        if (creditLeg.IsFailure)
        {
            logger.LogError("Hedef hesaba alacak yazılamadı: {Error}", creditLeg.Error);
            return;
        }

        workspace.RecordJournal(journal.Value, MovementType.TransferOut, source.BranchId, payload.InitiatedByUserId);
        workspace.Append(source, debitLeg.Value);
        workspace.Append(destination, creditLeg.Value);
        workspace.RegisterProcessed(
            settlementRequestId, nameof(ApprovalGrantedIntegrationEvent), payload.TransactionId, source.Id,
            $"Onaylandı ve gerçekleştirildi (checker: {notification.CheckerUserId})");

        source.Apply(debitLeg.Value);
        destination.Apply(creditLeg.Value);

        await eventBus.PublishAsync(
        [
            new MoneyMovementRecordedIntegrationEvent(
                source.Id, source.AccountNumber, payload.TransactionId, MovementDirection.Debit,
                MovementType.TransferOut, payload.Amount, source.Currency, source.Balance,
                destination.Id, destination.AccountNumber, source.BranchId, payload.InitiatedByUserId, now),

            new MoneyMovementRecordedIntegrationEvent(
                destination.Id, destination.AccountNumber, payload.TransactionId, MovementDirection.Credit,
                MovementType.TransferIn, payload.Amount, destination.Currency, destination.Balance,
                source.Id, source.AccountNumber, destination.BranchId, payload.InitiatedByUserId, now)
        ], cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Onaylanan transfer gerçekleştirildi. TransactionId={TransactionId}, Tutar={Amount}",
            payload.TransactionId, payload.Amount);
    }
}

/// <summary>Onay reddedildiginde bloke tutari serbest birakir; para hicbir zaman hareket etmemistir.</summary>
internal sealed class TransferApprovalRejectedHandler(
    LedgerWorkspace workspace,
    IClock clock,
    ILogger<TransferApprovalRejectedHandler> logger)
    : INotificationHandler<ApprovalRejectedIntegrationEvent>,
      INotificationHandler<ApprovalCancelledIntegrationEvent>
{
    public Task Handle(ApprovalRejectedIntegrationEvent notification, CancellationToken cancellationToken) =>
        ReleaseHoldAsync(
            notification.RequestType,
            notification.PayloadJson,
            notification.ApprovalRequestId,
            notification.CheckerUserId,
            notification.Comment ?? "Onay reddedildi.",
            cancellationToken);

    public Task Handle(ApprovalCancelledIntegrationEvent notification, CancellationToken cancellationToken) =>
        ReleaseHoldAsync(
            notification.RequestType,
            notification.PayloadJson,
            notification.ApprovalRequestId,
            notification.MakerUserId,
            notification.Reason,
            cancellationToken);

    private async Task ReleaseHoldAsync(
        string requestType,
        string payloadJson,
        Guid approvalRequestId,
        Guid decidedByUserId,
        string reason,
        CancellationToken cancellationToken)
    {
        if (requestType != ApprovalRequestTypes.HighValueTransfer) return;

        var payload = BankOpsJson.Deserialize<PendingTransferPayload>(payloadJson);
        if (payload is null) return;

        var releaseRequestId = $"{payload.RequestId}:released";
        if (await workspace.FindProcessedAsync(releaseRequestId, cancellationToken) is not null) return;

        var sourceResult = await workspace.LoadAsync(payload.FromAccountId, cancellationToken);
        if (sourceResult.IsFailure) return;

        var source = sourceResult.Value;

        var rejected = source.RejectHeldTransfer(
            payload.TransactionId, approvalRequestId, payload.Amount, reason, decidedByUserId, clock.UtcNow);

        if (rejected.IsFailure)
        {
            logger.LogWarning("Bloke serbest bırakılamadı: {Error}", rejected.Error);
            return;
        }

        workspace.Append(source, rejected.Value);
        workspace.RegisterProcessed(
            releaseRequestId, nameof(ApprovalRejectedIntegrationEvent), payload.TransactionId, source.Id,
            $"Reddedildi: {reason}");

        await workspace.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Transfer {TransactionId} reddedildi, {Amount} bloke serbest bırakıldı.",
            payload.TransactionId, payload.Amount);
    }
}
