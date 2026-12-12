using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure.Documents;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using Marten;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Infrastructure;

/// <summary>
/// <see cref="ILedgerService"/> implementasyonu — defterin diger modullere acilan tek kapisi.
/// Loan (kullandirim), Compliance (bloke) ve BatchOps (faiz, mutabakat) buradan gecer.
/// </summary>
internal sealed class LedgerService(
    LedgerWorkspace workspace,
    IDocumentSession session,
    IClock clock,
    IEventBus eventBus,
    ILogger<LedgerService> logger)
    : ILedgerService
{
    public async Task<Result<AccountSnapshot>> GetAccountAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        var summary = await session.LoadAsync<AccountSummary>(accountId, cancellationToken);

        return summary is null
            ? Result.Failure<AccountSnapshot>(Error.NotFound("ledger.account.not_found", "Hesap bulunamadı."))
            : Result.Success(ToSnapshot(summary));
    }

    public async Task<Result<AccountSnapshot>> GetAccountByNumberAsync(
        string accountNumber,
        CancellationToken cancellationToken = default)
    {
        var summary = await session.Query<AccountSummary>()
            .FirstOrDefaultAsync(a => a.AccountNumber == accountNumber, cancellationToken);

        return summary is null
            ? Result.Failure<AccountSnapshot>(Error.NotFound("ledger.account.not_found", "Hesap bulunamadı."))
            : Result.Success(ToSnapshot(summary));
    }

    public async Task<Result<PostingReceipt>> PostExternalEntryAsync(
        ExternalPostingRequest request,
        CancellationToken cancellationToken = default)
    {
        var processed = await workspace.FindProcessedAsync(request.RequestId, cancellationToken);
        if (processed is not null)
        {
            var existing = await session.LoadAsync<AccountSummary>(request.CreditAccountId, cancellationToken);
            return Result.Success(new PostingReceipt(
                processed.TransactionId, existing?.Balance ?? 0m, WasIdempotentReplay: true));
        }

        var targetResult = await workspace.LoadAsync(request.CreditAccountId, cancellationToken);
        if (targetResult.IsFailure) return Result.Failure<PostingReceipt>(targetResult.Error);

        var glResult = await workspace.LoadGlAsync(request.DebitGlCode, cancellationToken);
        if (glResult.IsFailure) return Result.Failure<PostingReceipt>(glResult.Error);

        var target = targetResult.Value;
        var gl = glResult.Value;
        var transactionId = DeterministicGuid.From("ledger.external", request.RequestId);
        var now = clock.UtcNow;
        var reference = request.Reference ?? request.Reason;

        var journal = DoubleEntryBookkeeper.ForExternalCredit(
            transactionId, gl.Ref, target.Ref, request.Amount, request.Currency, reference, now);
        if (journal.IsFailure) return Result.Failure<PostingReceipt>(journal.Error);

        var creditLeg = target.PostExternalCredit(
            transactionId, request.RequestId, request.Amount, request.Currency,
            request.SourceModule, request.Reason, gl.Id, request.InitiatedByUserId, now);
        if (creditLeg.IsFailure) return Result.Failure<PostingReceipt>(creditLeg.Error);

        var debitLeg = gl.PostGeneralLedgerLeg(
            transactionId, request.RequestId, PostingDirection.Debit, request.Amount, request.Currency,
            $"{request.SourceModule}: {request.Reason}", target.Ref, request.InitiatedByUserId, now);
        if (debitLeg.IsFailure) return Result.Failure<PostingReceipt>(debitLeg.Error);

        workspace.RecordJournal(journal.Value, MovementType.LoanDisbursement, target.BranchId, request.InitiatedByUserId);
        workspace.Append(target, creditLeg.Value);
        workspace.Append(gl, debitLeg.Value);
        workspace.RegisterProcessed(
            request.RequestId, nameof(ExternalPostingRequest), transactionId, target.Id, request.Reason);

        // Bakiye once BELLEKTE guncellenir ki yayinlanacak olay dogru bakiyeyi tasisin;
        // ardindan olay outbox'a kuyruklanir ve her sey TEK transaction'da kalicilasir.
        target.Apply(creditLeg.Value);

        await eventBus.PublishAsync(new MoneyMovementRecordedIntegrationEvent(
            target.Id, target.AccountNumber, transactionId, MovementDirection.Credit, MovementType.LoanDisbursement,
            request.Amount, target.Currency, target.Balance, gl.Id, request.DebitGlCode,
            target.BranchId, request.InitiatedByUserId, now), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new PostingReceipt(transactionId, target.Balance, false));
    }

    public async Task<Result> FreezeAccountAsync(
        FreezeAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        if (await workspace.FindProcessedAsync(request.RequestId, cancellationToken) is not null)
            return Result.Success();

        var accountResult = await workspace.LoadAsync(request.AccountId, cancellationToken);
        if (accountResult.IsFailure) return accountResult;

        var account = accountResult.Value;
        var frozen = account.Freeze(request.Reason, request.RequestedByUserId, request.RequestedByModule, clock.UtcNow);

        // Zaten bloke ise bunu hata olarak degil, istenen sonuca ulasilmis olarak kabul et.
        if (frozen.IsFailure)
            return frozen.Error.Code == "ledger.account.already_frozen" ? Result.Success() : Result.Failure(frozen.Error);

        workspace.Append(account, frozen.Value);
        workspace.RegisterProcessed(
            request.RequestId, nameof(FreezeAccountRequest), Guid.Empty, account.Id, request.Reason);

        await eventBus.PublishAsync(new AccountFrozenIntegrationEvent(
            account.Id, account.AccountNumber, request.Reason, request.RequestedByUserId, request.RequestedByModule),
            cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success();
    }

    public async Task<Result> UnfreezeAccountAsync(
        UnfreezeAccountRequest request,
        CancellationToken cancellationToken = default)
    {
        if (await workspace.FindProcessedAsync(request.RequestId, cancellationToken) is not null)
            return Result.Success();

        var accountResult = await workspace.LoadAsync(request.AccountId, cancellationToken);
        if (accountResult.IsFailure) return accountResult;

        var account = accountResult.Value;
        var unfrozen = account.Unfreeze(request.Reason, request.RequestedByUserId, clock.UtcNow);

        if (unfrozen.IsFailure)
            return unfrozen.Error.Code == "ledger.account.not_frozen" ? Result.Success() : Result.Failure(unfrozen.Error);

        workspace.Append(account, unfrozen.Value);
        workspace.RegisterProcessed(
            request.RequestId, nameof(UnfreezeAccountRequest), Guid.Empty, account.Id, request.Reason);

        await eventBus.PublishAsync(new AccountUnfrozenIntegrationEvent(
            account.Id, account.AccountNumber, request.Reason, request.RequestedByUserId), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success();
    }

    public async Task<Result<InterestAccrualSummary>> AccrueDailyInterestAsync(
        DateOnly businessDate,
        string requestId,
        CancellationToken cancellationToken = default)
    {
        if (await workspace.FindProcessedAsync(requestId, cancellationToken) is not null)
        {
            return Result.Success(new InterestAccrualSummary(
                businessDate, 0, 0m, Money.DefaultCurrency, WasIdempotentReplay: true));
        }

        var candidates = await session.Query<AccountSummary>()
            .Where(a => a.GlCode == null
                        && a.Status == AccountStatus.Active
                        && a.AnnualInterestRatePercent > 0m
                        && a.Balance > 0m)
            .ToListAsync(cancellationToken);

        var interestGlResult = await workspace.LoadGlAsync(GlAccountCodes.InterestExpense, cancellationToken);
        if (interestGlResult.IsFailure) return Result.Failure<InterestAccrualSummary>(interestGlResult.Error);

        var interestGl = interestGlResult.Value;
        var now = clock.UtcNow;
        var processedCount = 0;
        var totalAccrued = 0m;
        var currency = Money.DefaultCurrency;
        var movements = new List<MoneyMovementRecordedIntegrationEvent>();

        foreach (var candidate in candidates)
        {
            var accountResult = await workspace.LoadAsync(candidate.Id, cancellationToken);
            if (accountResult.IsFailure) continue;

            var account = accountResult.Value;
            var accountRequestId = $"{requestId}:{account.Id}";
            var transactionId = DeterministicGuid.From("ledger.interest", accountRequestId);

            var accrued = account.AccrueDailyInterest(
                transactionId, accountRequestId, businessDate, interestGl.Id, now);

            if (accrued.IsFailure)
            {
                logger.LogDebug(
                    "Faiz atlandı {AccountNumber}: {Error}", account.AccountNumber, accrued.Error.Message);
                continue;
            }

            var amount = accrued.Value.Amount;

            var journal = DoubleEntryBookkeeper.ForInterestAccrual(
                transactionId, account.Ref, interestGl.Ref, amount, account.Currency,
                $"Günlük faiz tahakkuku {businessDate:yyyy-MM-dd}", now);
            if (journal.IsFailure) continue;

            var glLeg = interestGl.PostGeneralLedgerLeg(
                transactionId, accountRequestId, PostingDirection.Debit, amount, account.Currency,
                $"Faiz gideri ({account.AccountNumber})", account.Ref, SystemUser.SystemUserId, now);
            if (glLeg.IsFailure) continue;

            workspace.RecordJournal(
                journal.Value, MovementType.InterestAccrual, account.BranchId, SystemUser.SystemUserId);
            workspace.Append(account, accrued.Value);
            workspace.Append(interestGl, glLeg.Value);

            // GL aggregate'i dongu icinde birden fazla kez append edildigi icin
            // beklenen versiyonu elle ilerlet (Append expectedVersion hesabi buna dayaniyor).
            interestGl.Apply(glLeg.Value);
            interestGl.Version++;

            account.Apply(accrued.Value);

            movements.Add(new MoneyMovementRecordedIntegrationEvent(
                account.Id, account.AccountNumber, transactionId, MovementDirection.Credit,
                MovementType.InterestAccrual, amount, account.Currency, account.Balance,
                interestGl.Id, GlAccountCodes.InterestExpense, account.BranchId, SystemUser.SystemUserId, now));

            processedCount++;
            totalAccrued += amount;
            currency = account.Currency;
        }

        workspace.RegisterProcessed(
            requestId, nameof(AccrueDailyInterestAsync), Guid.Empty, null,
            $"{processedCount} hesap, toplam {totalAccrued:F2} {currency}");

        await eventBus.PublishAsync(movements, cancellationToken);
        await workspace.CommitAsync(cancellationToken);

        logger.LogInformation(
            "Faiz tahakkuku tamamlandı. Tarih={BusinessDate}, Hesap={Count}, Toplam={Total}",
            businessDate, processedCount, totalAccrued);

        return Result.Success(new InterestAccrualSummary(
            businessDate, processedCount, totalAccrued, currency, false));
    }

    public async Task<Result<ReconciliationReport>> RunReconciliationAsync(
        DateOnly businessDate,
        CancellationToken cancellationToken = default)
    {
        // (1) Yevmiye tarafi: her kayit dengede mi, gunun toplam borcu = toplam alacagi mi?
        var entries = await session.Query<JournalEntryRecord>()
            .Where(j => j.BusinessDate == businessDate)
            .ToListAsync(cancellationToken);

        var totalDebits = entries.Sum(e => e.TotalDebits);
        var totalCredits = entries.Sum(e => e.TotalCredits);
        var mismatches = new List<ReconciliationMismatch>();

        foreach (var entry in entries.Where(e => !e.IsBalanced))
        {
            mismatches.Add(new ReconciliationMismatch(
                Guid.Empty, entry.Reference, entry.TotalDebits, entry.TotalCredits,
                $"Yevmiye {entry.Id} dengesiz: borç {entry.TotalDebits:F2} != alacak {entry.TotalCredits:F2}."));
        }

        // (2) Projeksiyon tarafi: her hesabin okuma modeli event replay ile ayni mi?
        var accounts = await session.Query<AccountSummary>().ToListAsync(cancellationToken);

        foreach (var summary in accounts)
        {
            var replayed = await session.Events.AggregateStreamAsync<Account>(summary.Id, token: cancellationToken);
            if (replayed is null)
            {
                mismatches.Add(new ReconciliationMismatch(
                    summary.Id, summary.AccountNumber, summary.Balance, 0m,
                    "Projeksiyon kaydı var ama event stream bulunamadı."));
                continue;
            }

            if (replayed.Balance != summary.Balance)
            {
                mismatches.Add(new ReconciliationMismatch(
                    summary.Id, summary.AccountNumber, summary.Balance, replayed.Balance,
                    "Projeksiyon bakiyesi event replay sonucundan farklı."));
            }
        }

        var report = new ReconciliationReport(
            businessDate,
            entries.Count,
            totalDebits,
            totalCredits,
            totalDebits == totalCredits,
            accounts.Count,
            mismatches);

        if (!report.IsClean)
        {
            logger.LogWarning(
                "Mutabakat temiz değil. Tarih={BusinessDate}, Dengeli={IsBalanced}, Sapma={MismatchCount}",
                businessDate, report.IsBalanced, mismatches.Count);
        }

        return Result.Success(report);
    }

    private static AccountSnapshot ToSnapshot(AccountSummary a) => new(
        a.Id, a.AccountNumber, a.OwnerName, a.Kind, a.Currency, a.Balance, a.HeldAmount,
        a.AvailableBalance, a.Status, a.BranchId, a.Version, a.OpenedAtUtc);
}
