using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;

namespace BankOps.Modules.Ledger.Application.Accounts;

public sealed record OpenAccountCommand(
    string OwnerName,
    AccountKind Kind,
    string Currency,
    Guid? BranchId,
    decimal AnnualInterestRatePercent) : IRequest<Result<OpenAccountResponse>>;

public sealed record OpenAccountResponse(Guid AccountId, string AccountNumber);

public sealed class OpenAccountCommandValidator : AbstractValidator<OpenAccountCommand>
{
    public OpenAccountCommandValidator()
    {
        RuleFor(x => x.OwnerName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Currency).NotEmpty().Length(3);
        RuleFor(x => x.AnnualInterestRatePercent).InclusiveBetween(0m, 100m);
        RuleFor(x => x.Kind)
            .Must(kind => kind is AccountKind.CustomerCurrent or AccountKind.CustomerSavings)
            .WithMessage("Bu uctan yalnizca musteri hesabi acilabilir. GL hesaplari seed ile olusturulur.");
    }
}

internal sealed class OpenAccountCommandHandler(
    LedgerWorkspace workspace,
    IAccountNumberGenerator accountNumberGenerator,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<OpenAccountCommand, Result<OpenAccountResponse>>
{
    public async Task<Result<OpenAccountResponse>> Handle(
        OpenAccountCommand request,
        CancellationToken cancellationToken)
    {
        var branchId = request.BranchId ?? currentUser.BranchId;
        if (branchId is null)
        {
            return Result.Failure<OpenAccountResponse>(Error.Validation(
                "ledger.account.branch_required", "Hesap acilacak sube belirtilmelidir."));
        }

        var access = LedgerAuthorization.EnsureBranchAccess(currentUser, branchId.Value);
        if (access.IsFailure) return Result.Failure<OpenAccountResponse>(access.Error);

        var accountId = Guid.NewGuid();
        var accountNumber = await accountNumberGenerator.NextAsync(branchId.Value, cancellationToken);

        var opened = Account.Open(
            accountId,
            accountNumber,
            request.OwnerName.Trim(),
            request.Kind,
            request.Currency,
            branchId.Value,
            glCode: null,
            request.AnnualInterestRatePercent,
            currentUser.UserId,
            clock.UtcNow);

        if (opened.IsFailure) return Result.Failure<OpenAccountResponse>(opened.Error);

        workspace.StartStream(accountId, opened.Value);

        await eventBus.PublishAsync(new AccountOpenedIntegrationEvent(
            accountId, accountNumber, request.OwnerName.Trim(), request.Kind,
            request.Currency.ToUpperInvariant(), branchId.Value, currentUser.UserId), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new OpenAccountResponse(accountId, accountNumber));
    }
}
