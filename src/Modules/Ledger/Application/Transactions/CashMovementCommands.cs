using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;

namespace BankOps.Modules.Ledger.Application.Transactions;

public sealed record MovementResponse(
    Guid TransactionId,
    decimal Balance,
    decimal AvailableBalance,
    string Currency,
    bool WasIdempotentReplay);

// ---------------------------------------------------------------------- Para yatirma

public sealed record DepositCommand(
    string RequestId,
    Guid AccountId,
    decimal Amount,
    string Currency,
    string Reference) : IRequest<Result<MovementResponse>>;

public sealed class DepositCommandValidator : AbstractValidator<DepositCommand>
{
    public DepositCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty().MaximumLength(128);
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.Amount).GreaterThan(0m).LessThanOrEqualTo(10_000_000m);
        RuleFor(x => x.Currency).NotEmpty().Length(3);
        RuleFor(x => x.Reference).NotEmpty().MaximumLength(200);
    }
}

internal sealed class DepositCommandHandler(
    LedgerWorkspace workspace,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<DepositCommand, Result<MovementResponse>>
{
    public async Task<Result<MovementResponse>> Handle(DepositCommand request, CancellationToken cancellationToken)
    {
        var replay = await CashMovement.TryReplayAsync(workspace, request.RequestId, cancellationToken);
        if (replay is not null) return replay;

        var accountResult = await workspace.LoadAsync(request.AccountId, cancellationToken);
        if (accountResult.IsFailure) return Result.Failure<MovementResponse>(accountResult.Error);

        var account = accountResult.Value;

        var access = LedgerAuthorization.EnsureBranchAccess(currentUser, account.BranchId);
        if (access.IsFailure) return Result.Failure<MovementResponse>(access.Error);

        var cashResult = await workspace.LoadBranchCashAsync(account.BranchId, cancellationToken);
        if (cashResult.IsFailure) return Result.Failure<MovementResponse>(cashResult.Error);

        var branchCash = cashResult.Value;
        var transactionId = DeterministicGuid.From("ledger.deposit", request.RequestId);
        var now = clock.UtcNow;

        // 1) Cift tarafli kayit once kurulur: dengesizse hicbir event uretilmez.
        var journal = DoubleEntryBookkeeper.ForDeposit(
            transactionId, account.Ref, branchCash.Ref, request.Amount, request.Currency, request.Reference, now);
        if (journal.IsFailure) return Result.Failure<MovementResponse>(journal.Error);

        // 2) Iki aggregate de kendi kararini verir.
        var deposited = account.Deposit(
            transactionId, request.RequestId, request.Amount, request.Currency,
            branchCash.Ref, request.Reference, currentUser.UserId, now);
        if (deposited.IsFailure) return Result.Failure<MovementResponse>(deposited.Error);

        var cashLeg = branchCash.PostGeneralLedgerLeg(
            transactionId, request.RequestId, PostingDirection.Debit, request.Amount, request.Currency,
            $"Nakit yatirma karsi bacagi ({account.AccountNumber})", account.Ref, currentUser.UserId, now);
        if (cashLeg.IsFailure) return Result.Failure<MovementResponse>(cashLeg.Error);

        // 3) Tek transaction: event'ler + inline projeksiyonlar + yevmiye + idempotency kaydi.
        workspace.RecordJournal(journal.Value, MovementType.Deposit, account.BranchId, currentUser.UserId);
        workspace.Append(account, deposited.Value);
        workspace.Append(branchCash, cashLeg.Value);
        workspace.RegisterProcessed(
            request.RequestId, nameof(DepositCommand), transactionId, account.Id,
            $"{request.Amount:F2} {request.Currency} yatirildi");

        // 4) Olay commit'ten ONCE kuyruklanir: outbox satiri da ayni transaction'a girer.
        //    Apply once cagrilir ki yayinlanan bakiye islem sonrasi degeri tasisin.
        account.Apply(deposited.Value);

        await eventBus.PublishAsync(new MoneyMovementRecordedIntegrationEvent(
            account.Id, account.AccountNumber, transactionId, MovementDirection.Credit, MovementType.Deposit,
            request.Amount, account.Currency, account.Balance, branchCash.Id, branchCash.AccountNumber,
            account.BranchId, currentUser.UserId, now), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new MovementResponse(
            transactionId, account.Balance, account.AvailableBalance, account.Currency, false));
    }
}

// ---------------------------------------------------------------------- Para cekme

public sealed record WithdrawCommand(
    string RequestId,
    Guid AccountId,
    decimal Amount,
    string Currency,
    string Reference) : IRequest<Result<MovementResponse>>;

public sealed class WithdrawCommandValidator : AbstractValidator<WithdrawCommand>
{
    public WithdrawCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty().MaximumLength(128);
        RuleFor(x => x.AccountId).NotEmpty();
        RuleFor(x => x.Amount).GreaterThan(0m).LessThanOrEqualTo(10_000_000m);
        RuleFor(x => x.Currency).NotEmpty().Length(3);
        RuleFor(x => x.Reference).NotEmpty().MaximumLength(200);
    }
}

internal sealed class WithdrawCommandHandler(
    LedgerWorkspace workspace,
    ComplianceGuard complianceGuard,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<WithdrawCommand, Result<MovementResponse>>
{
    public async Task<Result<MovementResponse>> Handle(WithdrawCommand request, CancellationToken cancellationToken)
    {
        var replay = await CashMovement.TryReplayAsync(workspace, request.RequestId, cancellationToken);
        if (replay is not null) return replay;

        var accountResult = await workspace.LoadAsync(request.AccountId, cancellationToken);
        if (accountResult.IsFailure) return Result.Failure<MovementResponse>(accountResult.Error);

        var account = accountResult.Value;

        var access = LedgerAuthorization.EnsureBranchAccess(currentUser, account.BranchId);
        if (access.IsFailure) return Result.Failure<MovementResponse>(access.Error);

        // Cikis yonlu hareket: acik ve kritik bir uyum kaydi varsa para cikamaz.
        var compliance = await complianceGuard.EnsureOutgoingAllowedAsync(
            account.Id, account.AccountNumber, cancellationToken);
        if (compliance.IsFailure) return Result.Failure<MovementResponse>(compliance.Error);

        var cashResult = await workspace.LoadBranchCashAsync(account.BranchId, cancellationToken);
        if (cashResult.IsFailure) return Result.Failure<MovementResponse>(cashResult.Error);

        var branchCash = cashResult.Value;
        var transactionId = DeterministicGuid.From("ledger.withdraw", request.RequestId);
        var now = clock.UtcNow;

        var journal = DoubleEntryBookkeeper.ForWithdrawal(
            transactionId, account.Ref, branchCash.Ref, request.Amount, request.Currency, request.Reference, now);
        if (journal.IsFailure) return Result.Failure<MovementResponse>(journal.Error);

        var withdrawn = account.Withdraw(
            transactionId, request.RequestId, request.Amount, request.Currency,
            branchCash.Ref, request.Reference, currentUser.UserId, now);
        if (withdrawn.IsFailure) return Result.Failure<MovementResponse>(withdrawn.Error);

        var cashLeg = branchCash.PostGeneralLedgerLeg(
            transactionId, request.RequestId, PostingDirection.Credit, request.Amount, request.Currency,
            $"Nakit cekme karsi bacagi ({account.AccountNumber})", account.Ref, currentUser.UserId, now);
        if (cashLeg.IsFailure) return Result.Failure<MovementResponse>(cashLeg.Error);

        workspace.RecordJournal(journal.Value, MovementType.Withdrawal, account.BranchId, currentUser.UserId);
        workspace.Append(account, withdrawn.Value);
        workspace.Append(branchCash, cashLeg.Value);
        workspace.RegisterProcessed(
            request.RequestId, nameof(WithdrawCommand), transactionId, account.Id,
            $"{request.Amount:F2} {request.Currency} cekildi");

        account.Apply(withdrawn.Value);

        await eventBus.PublishAsync(new MoneyMovementRecordedIntegrationEvent(
            account.Id, account.AccountNumber, transactionId, MovementDirection.Debit, MovementType.Withdrawal,
            request.Amount, account.Currency, account.Balance, branchCash.Id, branchCash.AccountNumber,
            account.BranchId, currentUser.UserId, now), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new MovementResponse(
            transactionId, account.Balance, account.AvailableBalance, account.Currency, false));
    }
}

internal static class CashMovement
{
    /// <summary>
    /// Ayni <c>RequestId</c> daha once islendiyse yeni event URETMEDEN kayitli sonucu doner.
    /// Aglarda tekrar gonderim, kullanicinin butona iki kez basmasi ve retry politikalari
    /// bu kontrol sayesinde cift kayit olusturmaz.
    /// </summary>
    public static async Task<Result<MovementResponse>?> TryReplayAsync(
        LedgerWorkspace workspace,
        string requestId,
        CancellationToken cancellationToken)
    {
        var processed = await workspace.FindProcessedAsync(requestId, cancellationToken);
        if (processed is null) return null;

        if (processed.PrimaryAccountId is null)
        {
            return Result.Success(new MovementResponse(
                processed.TransactionId, 0m, 0m, "TRY", WasIdempotentReplay: true));
        }

        var account = await workspace.LoadAsync(processed.PrimaryAccountId.Value, cancellationToken);
        if (account.IsFailure) return Result.Failure<MovementResponse>(account.Error);

        return Result.Success(new MovementResponse(
            processed.TransactionId,
            account.Value.Balance,
            account.Value.AvailableBalance,
            account.Value.Currency,
            WasIdempotentReplay: true));
    }
}
