using BankOps.Modules.Compliance.Domain;
using BankOps.Modules.Compliance.Domain.Rules;
using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BankOps.Modules.Compliance.Application.Screening;

/// <summary>
/// AML taramasi. Ledger'daki her para hareketi event'i buradan gecer.
/// <para>
/// Tarama ASENKRONDUR ve islemi BLOKE ETMEZ: gise operasyonunun kural motorunu beklemesi
/// kabul edilemez. Suphe olusursa islem geri alinmaz, INCELEME KUYRUGUNA dusulur —
/// gercek AML sureclerinin calisma sekli de budur.
/// </para>
/// </summary>
internal sealed class TransactionScreeningHandler(
    ComplianceDbContext dbContext,
    IEnumerable<IAmlRule> rules,
    IOptions<AmlRuleOptions> options,
    IClock clock,
    IEventBus eventBus,
    ILogger<TransactionScreeningHandler> logger)
    : INotificationHandler<MoneyMovementRecordedIntegrationEvent>
{
    public async Task Handle(
        MoneyMovementRecordedIntegrationEvent notification,
        CancellationToken cancellationToken)
    {
        var alreadyObserved = await dbContext.Observations.AnyAsync(
            o => o.TransactionId == notification.TransactionId
                 && o.AccountId == notification.AccountId
                 && o.Direction == notification.Direction,
            cancellationToken);

        if (alreadyObserved) return;

        var observation = new TransactionObservation(
            Guid.NewGuid(),
            notification.AccountId,
            notification.AccountNumber,
            notification.TransactionId,
            notification.Direction,
            notification.MovementType,
            notification.Amount,
            notification.Currency,
            notification.BalanceAfter,
            notification.CounterpartyAccountId,
            notification.BranchId,
            notification.InitiatedByUserId,
            notification.ValueDateUtc);

        dbContext.Observations.Add(observation);

        // Geriye bakilan pencere kural motorunun ayaridir; gozlem saklama suresi bunun
        // ALTINA inemez, aksi halde kurallar sessizce korlesir.
        var since = notification.ValueDateUtc.AddDays(-options.Value.HistoryWindowDays);
        var history = await dbContext.Observations
            .AsNoTracking()
            .Where(o => o.AccountId == notification.AccountId && o.OccurredAtUtc >= since)
            .ToListAsync(cancellationToken);

        // Yeni hareket henuz kaydedilmedigi icin gecmise elle eklenir.
        history.Add(observation);

        var context = new AmlEvaluationContext(observation, history, options.Value, clock.UtcNow);
        var findings = rules
            .Select(rule => rule.Evaluate(context))
            .Where(finding => finding is not null)
            .Select(finding => finding!)
            .ToList();

        var newCases = new List<SuspiciousActivityCase>();

        foreach (var finding in findings)
        {
            // Ayni hesap + ayni kural icin acik bir kayit varsa yenisini acma (gurultu kontrolu).
            var hasOpenCase = await dbContext.Cases.AnyAsync(
                c => c.AccountId == notification.AccountId
                     && c.RuleCode == finding.RuleCode
                     && (c.Status == ComplianceCaseStatus.Open
                         || c.Status == ComplianceCaseStatus.UnderReview
                         || c.Status == ComplianceCaseStatus.PendingRelease),
                cancellationToken);

            if (hasOpenCase) continue;

            var caseNumber = await NextCaseNumberAsync(cancellationToken);

            var @case = SuspiciousActivityCase.Open(
                caseNumber,
                notification.AccountId,
                notification.AccountNumber,
                notification.TransactionId,
                finding.RuleCode,
                finding.RuleName,
                finding.Severity,
                finding.Description,
                notification.Amount,
                notification.Currency,
                notification.BranchId,
                clock.UtcNow);

            dbContext.Cases.Add(@case);
            newCases.Add(@case);
        }

        foreach (var @case in newCases)
        {
            logger.LogWarning(
                "Supheli islem tespit edildi. Kayit={CaseNumber}, Kural={RuleCode}, Hesap={AccountNumber}",
                @case.CaseNumber, @case.RuleCode, @case.AccountNumber);

            await eventBus.PublishAsync(new SuspiciousActivityDetectedIntegrationEvent(
                @case.Id, @case.CaseNumber, @case.AccountId, @case.AccountNumber, @case.TransactionId,
                @case.RuleCode, @case.RuleName, @case.Severity, @case.Description,
                @case.Amount, @case.Currency, @case.BranchId), cancellationToken);
        }

        // Gozlem, acilan kayitlar ve duyurular tek transaction: uyum kuyruguna dusen
        // bir kaydin bildirimi kaybolamaz.
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private async Task<string> NextCaseNumberAsync(CancellationToken cancellationToken)
    {
        var today = clock.BusinessDate;
        var prefix = $"SAR-{today:yyyyMMdd}-";

        var countToday = await dbContext.Cases.CountAsync(
            c => c.CaseNumber.StartsWith(prefix), cancellationToken);

        return $"{prefix}{countToday + 1:D4}";
    }
}
