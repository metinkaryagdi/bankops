using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Modules.Ledger.Infrastructure.Documents;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using Marten;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Application.Transactions;

/// <summary>
/// Yanlis girilmis bir islemin duzeltilmesi. Kayit SILINMEZ — etkisini notrleyen
/// yeni bir kayit atilir (bkz. README > "Ters kayit").
/// </summary>
public sealed record ReverseTransactionCommand(
    string RequestId,
    Guid OriginalTransactionId,
    string Reason) : IRequest<Result<ReverseTransactionResponse>>;

public sealed record ReverseTransactionResponse(
    Guid ReversalTransactionId,
    Guid OriginalTransactionId,
    Guid ApprovalRequestId,
    string RequiredApproverRole,
    decimal Amount,
    string Currency,
    bool WasIdempotentReplay);

/// <summary>Onay motoruna tasinan opak payload.</summary>
public sealed record PendingReversalPayload(
    Guid ReversalTransactionId,
    string RequestId,
    Guid OriginalTransactionId,
    Guid CustomerAccountId,
    string CustomerAccountNumber,
    decimal Amount,
    string Currency,
    string Reason,
    Guid InitiatedByUserId,
    Guid BranchId);

public sealed class ReverseTransactionCommandValidator : AbstractValidator<ReverseTransactionCommand>
{
    public ReverseTransactionCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty().MaximumLength(128);
        RuleFor(x => x.OriginalTransactionId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MinimumLength(5).MaximumLength(500)
            .WithMessage("Ters kayit gerekcesi en az 5 karakter olmalidir.");
    }
}

internal sealed class ReverseTransactionCommandHandler(
    LedgerWorkspace workspace,
    IDocumentSession session,
    IApprovalService approvalService,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<ReverseTransactionCommandHandler> logger)
    : IRequestHandler<ReverseTransactionCommand, Result<ReverseTransactionResponse>>
{
    public async Task<Result<ReverseTransactionResponse>> Handle(
        ReverseTransactionCommand request,
        CancellationToken cancellationToken)
    {
        var processed = await workspace.FindProcessedAsync(request.RequestId, cancellationToken);
        if (processed is not null)
        {
            return Result.Success(new ReverseTransactionResponse(
                processed.TransactionId, request.OriginalTransactionId, Guid.Empty, string.Empty,
                0m, Money.DefaultCurrency, WasIdempotentReplay: true));
        }

        var original = await session.LoadAsync<JournalEntryRecord>(request.OriginalTransactionId, cancellationToken);
        if (original is null)
        {
            return Result.Failure<ReverseTransactionResponse>(Error.NotFound(
                "ledger.reversal.original_not_found",
                $"Ters kaydi alinacak islem bulunamadi: {request.OriginalTransactionId}."));
        }

        var customerLeg = await ResolveCustomerLegAsync(original, cancellationToken);
        if (customerLeg.IsFailure) return Result.Failure<ReverseTransactionResponse>(customerLeg.Error);

        var account = customerLeg.Value;

        var access = LedgerAuthorization.EnsureBranchAccess(currentUser, account.BranchId);
        if (access.IsFailure) return Result.Failure<ReverseTransactionResponse>(access.Error);

        var reversalTransactionId = DeterministicGuid.From("ledger.reversal", request.RequestId);
        var now = clock.UtcNow;

        // ON DOGRULAMA: kullaniciya HEMEN geri bildirim vermek icin karar burada da denenir.
        // Gercek karar onay geldiginde YENIDEN verilir — arada bakiye degismis olabilir.
        var rehearsal = account.ReverseMovement(
            reversalTransactionId, request.RequestId, request.OriginalTransactionId,
            request.Reason, approvalRequestId: Guid.Empty, currentUser.UserId, now);

        if (rehearsal.IsFailure) return Result.Failure<ReverseTransactionResponse>(rehearsal.Error);

        var amount = rehearsal.Value.Amount;

        var payload = new PendingReversalPayload(
            reversalTransactionId, request.RequestId, request.OriginalTransactionId,
            account.Id, account.AccountNumber, amount, account.Currency,
            request.Reason, currentUser.UserId, account.BranchId);

        var submission = new ApprovalSubmission(
            ApprovalRequestTypes.TransactionReversal,
            reversalTransactionId,
            $"Ters kayit: {amount:N2} {account.Currency} — {account.AccountNumber} ({request.Reason})",
            BankOpsJson.Serialize(payload),
            currentUser.UserId,
            currentUser.Role,
            account.BranchId,
            amount,
            account.Currency,
            request.RequestId);

        var routing = await approvalService.SubmitAsync(submission, cancellationToken);
        if (routing.IsFailure) return Result.Failure<ReverseTransactionResponse>(routing.Error);

        if (routing.Value.Outcome == ApprovalOutcome.AutoApproved)
        {
            // Seed'lenmis kural silinmis olabilir. Ters kayit onaysiz calismaz: acikca reddet.
            return Result.Failure<ReverseTransactionResponse>(Error.Rule(
                "ledger.reversal.approval_rule_missing",
                "Ters kayit icin onay kurali tanimli degil; islem onaysiz yapilamaz."));
        }

        // KARAR NOTU: Ters kayit icin fon BLOKE EDILMEZ. Bloke, "bu para birazdan cikacak"
        // demektir; ters kayit ise bir duzeltmedir ve tutarin o hesapta durmasi garanti
        // edilemez. Bakiye onay aninda yeniden kontrol edilir; yetersizse ters kayit reddedilir.
        workspace.RegisterProcessed(
            request.RequestId, nameof(ReverseTransactionCommand), reversalTransactionId, account.Id,
            $"Ters kayit onay bekliyor: {amount:F2} {account.Currency} ({request.OriginalTransactionId})");

        await workspace.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Ters kayit onaya sunuldu. Orijinal={OriginalTransactionId}, Ters={ReversalTransactionId}",
            request.OriginalTransactionId, reversalTransactionId);

        return Result.Success(new ReverseTransactionResponse(
            reversalTransactionId, request.OriginalTransactionId, routing.Value.ApprovalRequestId!.Value,
            routing.Value.RequiredRole!, amount, account.Currency, false));
    }

    /// <summary>
    /// Yevmiye kaydinin MUSTERI bacagini bulur. Ters kaydin anlamsal sahibi musteri hesabidir;
    /// GL bacaklari otomatik olarak karsi tarafta olusur.
    /// </summary>
    private async Task<Result<Domain.Accounts.Account>> ResolveCustomerLegAsync(
        JournalEntryRecord original,
        CancellationToken cancellationToken)
    {
        foreach (var posting in original.Postings)
        {
            var candidate = await workspace.LoadAsync(posting.AccountId, cancellationToken);
            if (candidate.IsFailure) continue;

            if (!candidate.Value.Kind.IsGeneralLedger()) return candidate;
        }

        return Result.Failure<Domain.Accounts.Account>(Error.Rule(
            "ledger.reversal.no_customer_leg",
            "Bu islemin musteri bacagi yok; yalnizca GL hesaplari arasindaki kayitlar bu uctan ters kaydedilemez."));
    }
}
