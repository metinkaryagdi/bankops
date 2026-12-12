using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Application.Accounts;

public sealed record FreezeAccountCommand(Guid AccountId, string Reason) : IRequest<Result>;

public sealed class FreezeAccountCommandValidator : AbstractValidator<FreezeAccountCommand>
{
    public FreezeAccountCommandValidator()
    {
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

internal sealed class FreezeAccountCommandHandler(
    LedgerWorkspace workspace,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<FreezeAccountCommand, Result>
{
    public async Task<Result> Handle(FreezeAccountCommand request, CancellationToken cancellationToken)
    {
        var accountResult = await workspace.LoadAsync(request.AccountId, cancellationToken);
        if (accountResult.IsFailure) return accountResult;

        var account = accountResult.Value;
        var frozen = account.Freeze(request.Reason, currentUser.UserId, BankOpsModules.Ledger, clock.UtcNow);
        if (frozen.IsFailure) return Result.Failure(frozen.Error);

        workspace.Append(account, frozen.Value);

        await eventBus.PublishAsync(new AccountFrozenIntegrationEvent(
            account.Id, account.AccountNumber, request.Reason, currentUser.UserId, BankOpsModules.Ledger),
            cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success();
    }
}

public sealed record UnfreezeAccountCommand(Guid AccountId, string Reason) : IRequest<Result>;

internal sealed class UnfreezeAccountCommandHandler(
    LedgerWorkspace workspace,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<UnfreezeAccountCommand, Result>
{
    public async Task<Result> Handle(UnfreezeAccountCommand request, CancellationToken cancellationToken)
    {
        var accountResult = await workspace.LoadAsync(request.AccountId, cancellationToken);
        if (accountResult.IsFailure) return accountResult;

        var account = accountResult.Value;
        var unfrozen = account.Unfreeze(request.Reason, currentUser.UserId, clock.UtcNow);
        if (unfrozen.IsFailure) return Result.Failure(unfrozen.Error);

        workspace.Append(account, unfrozen.Value);

        await eventBus.PublishAsync(new AccountUnfrozenIntegrationEvent(
            account.Id, account.AccountNumber, request.Reason, currentUser.UserId), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success();
    }
}

/// <summary>
/// Hesap kapatma. <b>Her zaman onaya tabidir</b> (esik 0).
/// <para>
/// KARAR NOTU (P1.1): <c>ApprovalRequestTypes.AccountClosure</c> sozlesmede ilan edilmisti
/// ama ne seed'lenmis bir kurali ne de bir tuketicisi vardi — yani sozlesme bir sey vaat
/// edip tutmuyordu. Sabiti silmek yerine akis tamamlandi: hesap kapatma bankacilikta klasik
/// bir cift-kontrol islemidir ve onay motorunun "yeni tuketici motoru hic acmadan eklenir"
/// iddiasini KANITLAR.
/// </para>
/// </summary>
public sealed record CloseAccountCommand(string RequestId, Guid AccountId, string Reason)
    : IRequest<Result<CloseAccountResponse>>;

public sealed record CloseAccountResponse(
    Guid AccountId,
    Guid ApprovalRequestId,
    string RequiredApproverRole,
    bool WasIdempotentReplay);

/// <summary>Onay motoruna tasinan opak payload.</summary>
public sealed record PendingClosurePayload(
    Guid AccountId,
    string AccountNumber,
    string Reason,
    string RequestId,
    Guid RequestedByUserId,
    Guid BranchId);

public sealed class CloseAccountCommandValidator : AbstractValidator<CloseAccountCommand>
{
    public CloseAccountCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty().MaximumLength(128);
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(500);
    }
}

internal sealed class CloseAccountCommandHandler(
    LedgerWorkspace workspace,
    IApprovalService approvalService,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<CloseAccountCommand, Result<CloseAccountResponse>>
{
    public async Task<Result<CloseAccountResponse>> Handle(
        CloseAccountCommand request,
        CancellationToken cancellationToken)
    {
        if (await workspace.FindProcessedAsync(request.RequestId, cancellationToken) is not null)
        {
            return Result.Success(new CloseAccountResponse(
                request.AccountId, Guid.Empty, string.Empty, WasIdempotentReplay: true));
        }

        var accountResult = await workspace.LoadAsync(request.AccountId, cancellationToken);
        if (accountResult.IsFailure) return Result.Failure<CloseAccountResponse>(accountResult.Error);

        var account = accountResult.Value;

        var access = LedgerAuthorization.EnsureBranchAccess(currentUser, account.BranchId);
        if (access.IsFailure) return Result.Failure<CloseAccountResponse>(access.Error);

        // ON DOGRULAMA: bakiye sifir mi, bloke var mi? Kullaniciya hemen geri bildirim ver.
        // Kural onay aninda YENIDEN calisir — arada hesaba para girmis olabilir.
        var rehearsal = account.Close(request.Reason, currentUser.UserId, clock.UtcNow);
        if (rehearsal.IsFailure) return Result.Failure<CloseAccountResponse>(rehearsal.Error);

        var payload = new PendingClosurePayload(
            account.Id, account.AccountNumber, request.Reason, request.RequestId,
            currentUser.UserId, account.BranchId);

        var submission = new ApprovalSubmission(
            ApprovalRequestTypes.AccountClosure,
            account.Id,
            $"Hesap kapatma: {account.AccountNumber} ({account.OwnerName}) — {request.Reason}",
            BankOpsJson.Serialize(payload),
            currentUser.UserId,
            currentUser.Role,
            account.BranchId,
            Amount: null,
            account.Currency,
            request.RequestId);

        var routing = await approvalService.SubmitAsync(submission, cancellationToken);
        if (routing.IsFailure) return Result.Failure<CloseAccountResponse>(routing.Error);

        if (routing.Value.Outcome == ApprovalOutcome.AutoApproved)
        {
            return Result.Failure<CloseAccountResponse>(Error.Rule(
                "ledger.account.closure_rule_missing",
                "Hesap kapatma için onay kuralı tanımlı değil; işlem onaysız yapılamaz."));
        }

        workspace.RegisterProcessed(
            request.RequestId, nameof(CloseAccountCommand), account.Id, account.Id,
            $"Kapatma onay bekliyor: {account.AccountNumber}");

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new CloseAccountResponse(
            account.Id, routing.Value.ApprovalRequestId!.Value, routing.Value.RequiredRole!, false));
    }
}

/// <summary>
/// Onaylanan hesap kapatmayi uygular.
/// <para>
/// Approval modulunde HICBIR degisiklik gerekmedi: yeni bir tuketici, yeni bir seed kurali,
/// bitti. Motorun domain-agnostikligi tam olarak bu demek.
/// </para>
/// </summary>
internal sealed class AccountClosureApprovalHandler(
    LedgerWorkspace workspace,
    IClock clock,
    IEventBus eventBus,
    ILogger<AccountClosureApprovalHandler> logger)
    : INotificationHandler<ApprovalGrantedIntegrationEvent>
{
    public async Task Handle(ApprovalGrantedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        if (notification.RequestType != ApprovalRequestTypes.AccountClosure) return;

        var payload = BankOpsJson.Deserialize<PendingClosurePayload>(notification.PayloadJson);
        if (payload is null)
        {
            logger.LogError("Hesap kapatma payload'i çözülemedi: {ApprovalRequestId}", notification.ApprovalRequestId);
            return;
        }

        // "En az bir kez" teslim: ayni onay iki kez gelirse ikinci kez kapatma denenmez.
        var settlementRequestId = $"{payload.RequestId}:closed";
        if (await workspace.FindProcessedAsync(settlementRequestId, cancellationToken) is not null) return;

        var accountResult = await workspace.LoadAsync(payload.AccountId, cancellationToken);
        if (accountResult.IsFailure)
        {
            logger.LogError("Kapatılacak hesap yüklenemedi: {AccountId}", payload.AccountId);
            return;
        }

        var account = accountResult.Value;

        // KURAL ONAY ANINDA YENIDEN CALISIR: talep ile karar arasinda hesaba para girmis
        // olabilir. Bakiyesi sifir olmayan hesap kapatilamaz.
        var closed = account.Close(payload.Reason, notification.CheckerUserId, clock.UtcNow);
        if (closed.IsFailure)
        {
            logger.LogWarning(
                "Onaylanan kapatma uygulanamadı: {ErrorCode} - {ErrorMessage}",
                closed.Error.Code, closed.Error.Message);
            return;
        }

        workspace.Append(account, closed.Value);
        workspace.RegisterProcessed(
            settlementRequestId, nameof(ApprovalGrantedIntegrationEvent), account.Id, account.Id,
            $"Kapatma onaylandı (checker: {notification.CheckerUserId})");

        await eventBus.PublishAsync(new AccountClosedIntegrationEvent(
            account.Id, account.AccountNumber, payload.Reason, notification.CheckerUserId), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        logger.LogInformation("Hesap kapatıldı: {AccountNumber}", account.AccountNumber);
    }
}
