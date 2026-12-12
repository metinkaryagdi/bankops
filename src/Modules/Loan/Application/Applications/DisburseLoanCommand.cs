using BankOps.Modules.Loan.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Loan.Application.Applications;

public sealed record DisburseLoanCommand(Guid ApplicationId, Guid TargetAccountId)
    : IRequest<Result<DisburseLoanResponse>>;

public sealed record DisburseLoanResponse(Guid LedgerTransactionId, decimal NewAccountBalance);

/// <summary>
/// Kredi kullandirimi — Loan ve Ledger modullerinin bulustugu nokta.
/// <para>
/// Loan modulu defteri BILMEZ: hangi tabloya yazildigini, event sourcing oldugunu,
/// cift tarafli kaydin nasil kuruldugunu gormez. Tek gordugu <see cref="ILedgerService"/>
/// sozlesmesidir. Ledger yarin ayri bir servise cikarilsa bu kod degismez, sadece
/// arayuzun implementasyonu HTTP/gRPC istemcisine doner.
/// </para>
/// </summary>
internal sealed class DisburseLoanCommandHandler(
    LoanDbContext dbContext,
    ILedgerService ledgerService,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<DisburseLoanCommand, Result<DisburseLoanResponse>>
{
    public async Task<Result<DisburseLoanResponse>> Handle(
        DisburseLoanCommand request,
        CancellationToken cancellationToken)
    {
        var application = await dbContext.Applications
            .FirstOrDefaultAsync(a => a.Id == request.ApplicationId, cancellationToken);

        if (application is null)
            return Result.Failure<DisburseLoanResponse>(Error.NotFound("loan.not_found", "Kredi başvurusu bulunamadı."));

        if (application.Status != LoanApplicationStatus.Approved)
        {
            return Result.Failure<DisburseLoanResponse>(Error.Conflict(
                "loan.not_approved",
                $"Kullandırım için başvuru 'Approved' durumunda olmalıdır (mevcut: {application.Status})."));
        }

        var targetAccount = await ledgerService.GetAccountAsync(request.TargetAccountId, cancellationToken);
        if (targetAccount.IsFailure) return Result.Failure<DisburseLoanResponse>(targetAccount.Error);

        if (targetAccount.Value.Status != AccountStatus.Active)
        {
            return Result.Failure<DisburseLoanResponse>(Error.Rule(
                "loan.target_account_not_active", "Kullandırım yapılacak hesap aktif değil."));
        }

        if (!string.Equals(targetAccount.Value.Currency, application.Currency, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure<DisburseLoanResponse>(Error.Rule(
                "loan.currency_mismatch",
                $"Hesap para birimi ({targetAccount.Value.Currency}) kredi para birimiyle ({application.Currency}) uyuşmuyor."));
        }

        // Idempotency anahtari basvuru kimliginden turetilir: ayni kredi iki kez kullandirilmaz.
        var posting = await ledgerService.PostExternalEntryAsync(new ExternalPostingRequest(
            RequestId: $"loan-disbursement:{application.Id}",
            SourceModule: BankOpsModules.Loan,
            Reason: $"Kredi kullandırımı {application.ApplicationNumber}",
            DebitGlCode: GlAccountCodes.LoanDisbursement,
            CreditAccountId: request.TargetAccountId,
            Amount: application.RequestedAmount,
            Currency: application.Currency,
            InitiatedByUserId: currentUser.UserId,
            Reference: application.ApplicationNumber), cancellationToken);

        if (posting.IsFailure) return Result.Failure<DisburseLoanResponse>(posting.Error);

        var marked = application.MarkDisbursed(
            request.TargetAccountId, posting.Value.TransactionId, currentUser.UserId, clock.UtcNow);

        if (marked.IsFailure) return Result.Failure<DisburseLoanResponse>(marked.Error);

        await eventBus.PublishAsync(new LoanDisbursedIntegrationEvent(
            application.Id, application.ApplicationNumber, request.TargetAccountId,
            application.RequestedAmount, application.Currency, posting.Value.TransactionId,
            currentUser.UserId), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new DisburseLoanResponse(
            posting.Value.TransactionId, posting.Value.ResultingBalance));
    }
}
