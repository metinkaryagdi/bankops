using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Application.Transactions;

public sealed record TransferCommand(
    string RequestId,
    Guid FromAccountId,
    Guid ToAccountId,
    decimal Amount,
    string Currency,
    string Reference) : IRequest<Result<TransferResponse>>;

public sealed record TransferResponse(
    Guid TransactionId,
    TransferOutcome Outcome,
    Guid? ApprovalRequestId,
    string? RequiredApproverRole,
    decimal SourceBalance,
    decimal SourceAvailableBalance,
    string Currency,
    bool WasIdempotentReplay);

public enum TransferOutcome
{
    /// <summary>Esik altinda kaldi, transfer aninda gerceklesti.</summary>
    Completed = 0,

    /// <summary>Esik ustunde; fon bloke edildi, checker karari bekleniyor.</summary>
    PendingApproval = 1
}

/// <summary>
/// Onay motoruna tasinan opak payload. Onay verildiginde Ledger bu payload'i geri okuyup
/// transferi tamamlar — motor icerigi hakkinda hicbir sey bilmez.
/// </summary>
public sealed record PendingTransferPayload(
    Guid TransactionId,
    string RequestId,
    Guid FromAccountId,
    string FromAccountNumber,
    Guid ToAccountId,
    string ToAccountNumber,
    decimal Amount,
    string Currency,
    string Reference,
    Guid InitiatedByUserId,
    Guid BranchId);

public sealed class TransferCommandValidator : AbstractValidator<TransferCommand>
{
    public TransferCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty().MaximumLength(128);
        RuleFor(x => x.FromAccountId).NotEmpty();
        RuleFor(x => x.ToAccountId).NotEmpty()
            .NotEqual(x => x.FromAccountId).WithMessage("Kaynak ve hedef hesap aynı olamaz.");
        RuleFor(x => x.Amount).GreaterThan(0m).LessThanOrEqualTo(10_000_000m);
        RuleFor(x => x.Currency).NotEmpty().Length(3);
        RuleFor(x => x.Reference).NotEmpty().MaximumLength(200);
    }
}

internal sealed class TransferCommandHandler(
    LedgerWorkspace workspace,
    IApprovalService approvalService,
    ComplianceGuard complianceGuard,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus,
    ILogger<TransferCommandHandler> logger)
    : IRequestHandler<TransferCommand, Result<TransferResponse>>
{
    public async Task<Result<TransferResponse>> Handle(TransferCommand request, CancellationToken cancellationToken)
    {
        var processed = await workspace.FindProcessedAsync(request.RequestId, cancellationToken);
        if (processed is not null) return await ReplayAsync(processed.TransactionId, processed.PrimaryAccountId, cancellationToken);

        var sourceResult = await workspace.LoadAsync(request.FromAccountId, cancellationToken);
        if (sourceResult.IsFailure) return Result.Failure<TransferResponse>(sourceResult.Error);

        var destinationResult = await workspace.LoadAsync(request.ToAccountId, cancellationToken);
        if (destinationResult.IsFailure) return Result.Failure<TransferResponse>(destinationResult.Error);

        var source = sourceResult.Value;
        var destination = destinationResult.Value;

        var access = LedgerAuthorization.EnsureBranchAccess(currentUser, source.BranchId);
        if (access.IsFailure) return Result.Failure<TransferResponse>(access.Error);

        // Transferin CIKIS bacagi: acik ve kritik bir uyum kaydi varsa para cikamaz.
        // Hedef hesap kontrol EDILMEZ; para girisini engellemek bir uyum tedbiri degildir.
        var compliance = await complianceGuard.EnsureOutgoingAllowedAsync(
            source.Id, source.AccountNumber, cancellationToken);
        if (compliance.IsFailure) return Result.Failure<TransferResponse>(compliance.Error);

        var transactionId = DeterministicGuid.From("ledger.transfer", request.RequestId);
        var now = clock.UtcNow;

        // Once esik sorulur (salt-okunur): onay gerekmiyorsa hicbir yan etki olusturmadan
        // transferi tek transaction'da tamamlayabiliriz.
        var requirement = await approvalService.EvaluateRequirementAsync(
            ApprovalRequestTypes.HighValueTransfer, request.Amount, request.Currency, cancellationToken);
        if (requirement.IsFailure) return Result.Failure<TransferResponse>(requirement.Error);

        return requirement.Value.ApprovalRequired
            ? await HoldForApprovalAsync(request, source, destination, transactionId, now, cancellationToken)
            : await ExecuteImmediatelyAsync(request, source, destination, transactionId, now, cancellationToken);
    }

    private async Task<Result<TransferResponse>> ExecuteImmediatelyAsync(
        TransferCommand request,
        Domain.Accounts.Account source,
        Domain.Accounts.Account destination,
        Guid transactionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var journal = DoubleEntryBookkeeper.ForTransfer(
            transactionId, source.Ref, destination.Ref, request.Amount, request.Currency, request.Reference, now);
        if (journal.IsFailure) return Result.Failure<TransferResponse>(journal.Error);

        var debitLeg = source.InitiateTransfer(
            transactionId, request.RequestId, destination.Ref, request.Amount, request.Currency,
            request.Reference, currentUser.UserId, now);
        if (debitLeg.IsFailure) return Result.Failure<TransferResponse>(debitLeg.Error);

        var creditLeg = destination.ReceiveTransfer(
            transactionId, request.RequestId, source.Ref, request.Amount, request.Currency,
            request.Reference, currentUser.UserId, now);
        if (creditLeg.IsFailure) return Result.Failure<TransferResponse>(creditLeg.Error);

        workspace.RecordJournal(journal.Value, MovementType.TransferOut, source.BranchId, currentUser.UserId);
        workspace.Append(source, debitLeg.Value);
        workspace.Append(destination, creditLeg.Value);
        workspace.RegisterProcessed(
            request.RequestId, nameof(TransferCommand), transactionId, source.Id,
            $"{request.Amount:F2} {request.Currency} -> {destination.AccountNumber}");

        source.Apply(debitLeg.Value);
        destination.Apply(creditLeg.Value);

        await PublishMovementsAsync(source, destination, transactionId, request.Amount, now, cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new TransferResponse(
            transactionId, TransferOutcome.Completed, null, null,
            source.Balance, source.AvailableBalance, source.Currency, false));
    }

    /// <summary>
    /// Esik ustu transfer: fon bloke edilir ve onay talebi kuyruklanir.
    /// <para>
    /// KARAR NOTU (P0.2): Onceden once onay talebi (EF/Postgres) yazilir, sonra bloke (Marten)
    /// kaydedilirdi. Ikisi ayri transaction oldugu icin arada bir cokme "oksuz onay talebi"
    /// birakabiliyordu: maker islemin basarisiz oldugunu gorurken kuyrukta hala onaylanabilir
    /// bir talep duruyordu — ve o talep onaylanirsa para, hic bloke edilmemis bir hesaptan cikardi.
    /// Telafi edici <c>CancelAsync</c> bunu yalnizca "en iyi caba" ile kapatiyordu.
    /// </para>
    /// <para>
    /// Yeni sira: <b>once bloke, sonra outbox ile onay talebi</b>. Bloke, idempotency belgesi ve
    /// onay talebi TEK Marten transaction'inda yazilir; onay motoru talebi outbox'tan sonradan
    /// isler. Bir cokme yalnizca "hic bir sey olmadi" sonucunu verebilir — oksuz talep
    /// yapisal olarak imkansizdir ve telafi mekanizmasina gerek kalmaz.
    /// </para>
    /// </summary>
    private async Task<Result<TransferResponse>> HoldForApprovalAsync(
        TransferCommand request,
        Domain.Accounts.Account source,
        Domain.Accounts.Account destination,
        Guid transactionId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var payload = new PendingTransferPayload(
            transactionId, request.RequestId, source.Id, source.AccountNumber,
            destination.Id, destination.AccountNumber, request.Amount, request.Currency,
            request.Reference, currentUser.UserId, source.BranchId);

        var submission = new ApprovalSubmission(
            ApprovalRequestTypes.HighValueTransfer,
            transactionId,
            $"{request.Amount:N2} {request.Currency} transfer: {source.AccountNumber} -> {destination.AccountNumber}",
            BankOpsJson.Serialize(payload),
            currentUser.UserId,
            currentUser.Role,
            source.BranchId,
            request.Amount,
            request.Currency,
            request.RequestId);

        // SubmitAsync artik hicbir sey YAZMAZ: esigi cozer ve talebi outbox'a kuyruklar.
        var routing = await approvalService.SubmitAsync(submission, cancellationToken);
        if (routing.IsFailure) return Result.Failure<TransferResponse>(routing.Error);

        if (routing.Value.Outcome == ApprovalOutcome.AutoApproved)
        {
            // Esik kurallari iki cagri arasinda degistiyse dogrudan calistir.
            return await ExecuteImmediatelyAsync(request, source, destination, transactionId, now, cancellationToken);
        }

        var approvalRequestId = routing.Value.ApprovalRequestId!.Value;

        var held = source.HoldForApproval(
            transactionId, request.RequestId, approvalRequestId, destination.Ref,
            request.Amount, request.Currency, request.Reference, currentUser.UserId, now);

        // Bloke kurulamadiysa hicbir sey commit edilmez; kuyruklanan onay talebi de
        // ayni transaction'a bagli oldugu icin ASLA yazilmaz.
        if (held.IsFailure) return Result.Failure<TransferResponse>(held.Error);

        workspace.Append(source, held.Value);
        workspace.RegisterProcessed(
            request.RequestId, nameof(TransferCommand), transactionId, source.Id,
            $"Onay bekliyor: {request.Amount:F2} {request.Currency}");

        source.Apply(held.Value);

        await eventBus.PublishAsync(new TransferHeldForApprovalIntegrationEvent(
            source.Id, transactionId, approvalRequestId, request.Amount, request.Currency,
            destination.Id, currentUser.UserId), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Transfer onaya düştü. TransactionId={TransactionId}, Talep={ApprovalRequestId}, Rol={RequiredRole}",
            transactionId, approvalRequestId, routing.Value.RequiredRole);

        return Result.Success(new TransferResponse(
            transactionId, TransferOutcome.PendingApproval, approvalRequestId, routing.Value.RequiredRole,
            source.Balance, source.AvailableBalance, source.Currency, false));
    }

    private Task PublishMovementsAsync(
        Domain.Accounts.Account source,
        Domain.Accounts.Account destination,
        Guid transactionId,
        decimal amount,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        eventBus.PublishAsync(
        [
            new MoneyMovementRecordedIntegrationEvent(
                source.Id, source.AccountNumber, transactionId, MovementDirection.Debit, MovementType.TransferOut,
                amount, source.Currency, source.Balance, destination.Id, destination.AccountNumber,
                source.BranchId, currentUser.UserId, now),

            new MoneyMovementRecordedIntegrationEvent(
                destination.Id, destination.AccountNumber, transactionId, MovementDirection.Credit, MovementType.TransferIn,
                amount, destination.Currency, destination.Balance, source.Id, source.AccountNumber,
                destination.BranchId, currentUser.UserId, now)
        ], cancellationToken);

    private async Task<Result<TransferResponse>> ReplayAsync(
        Guid transactionId,
        Guid? sourceAccountId,
        CancellationToken cancellationToken)
    {
        if (sourceAccountId is null)
        {
            return Result.Success(new TransferResponse(
                transactionId, TransferOutcome.Completed, null, null, 0m, 0m, "TRY", true));
        }

        var source = await workspace.LoadAsync(sourceAccountId.Value, cancellationToken);
        if (source.IsFailure) return Result.Failure<TransferResponse>(source.Error);

        return Result.Success(new TransferResponse(
            transactionId, TransferOutcome.Completed, null, null,
            source.Value.Balance, source.Value.AvailableBalance, source.Value.Currency, true));
    }
}
