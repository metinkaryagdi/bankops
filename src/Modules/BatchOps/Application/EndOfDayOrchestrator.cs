using System.Diagnostics;
using BankOps.Modules.BatchOps.Domain;
using BankOps.Modules.BatchOps.Infrastructure.Persistence;
using BankOps.Shared.Contracts.BatchOps;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.BatchOps.Application;

public sealed record EndOfDayResult(
    Guid RunId,
    DateOnly BusinessDate,
    EndOfDayStatus Status,
    TimeSpan Duration,
    IReadOnlyList<EndOfDayStepResult> Steps,
    DailySummarySnapshot? Summary);

public sealed record EndOfDayStepResult(string Name, bool Succeeded, string Outcome, long DurationMs);

public sealed record DailySummarySnapshot(
    DateOnly BusinessDate,
    int JournalEntryCount,
    decimal TotalDebits,
    decimal TotalCredits,
    bool IsBalanced,
    int AccountCount,
    int MismatchCount,
    int InterestAccountsProcessed,
    decimal InterestAccrued,
    string Currency,
    bool IsClean);

/// <summary>
/// Gun sonu orkestrasyonu.
/// <para>
/// BatchOps HESAPLAMA YAPMAZ — faiz formulunu, mutabakat mantigini bilmez.
/// Yalnizca SIRAYI ve KAYDI yonetir; isin kendisi <see cref="ILedgerService"/> uzerinden
/// sahibi olan modulde calisir. Bu ayrim sayesinde faiz kurali degistiginde
/// batch modulune dokunulmaz.
/// </para>
/// <para>
/// Bir adim patlarsa sonraki adimlar YINE DE calisir: mutabakat raporu, faiz tahakkuku
/// basarisiz olsa bile alinmalidir — aksi halde sabah hicbir bilgi olmaz.
/// </para>
/// </summary>
internal sealed class EndOfDayOrchestrator(
    BatchOpsDbContext dbContext,
    ILedgerService ledgerService,
    IClock clock,
    IEventBus eventBus,
    ILogger<EndOfDayOrchestrator> logger)
{
    public const string InterestAccrualStep = "Günlük faiz tahakkuku";
    public const string ReconciliationStep = "Mutabakat";
    public const string DailySummaryStep = "Günlük özet raporu";

    public async Task<Result<EndOfDayResult>> RunAsync(
        DateOnly businessDate,
        Guid triggeredByUserId,
        bool isManual,
        CancellationToken cancellationToken)
    {
        // Takilip kalmis calismalari (surec cokmesi vb.) once kapat; aksi halde
        // "zaten calisiyor" hatasi gun sonunu kalici olarak bloke ederdi.
        await CloseStaleRunsAsync(businessDate, cancellationToken);

        var alreadyRunning = await dbContext.Runs.AnyAsync(
            r => r.BusinessDate == businessDate && r.Status == EndOfDayStatus.Running, cancellationToken);

        if (alreadyRunning)
        {
            return Result.Failure<EndOfDayResult>(Error.Conflict(
                "batch.eod.already_running", $"{businessDate:yyyy-MM-dd} için bir gün sonu çalışması zaten devam ediyor."));
        }

        var run = EndOfDayRun.Start(businessDate, triggeredByUserId, isManual, clock.UtcNow);
        dbContext.Runs.Add(run);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Gün sonu başladı. Tarih={BusinessDate}, Çalışma={RunId}, Elle={IsManual}",
            businessDate, run.Id, isManual);

        try
        {
            return await ExecuteStepsAsync(run, businessDate, triggeredByUserId, cancellationToken);
        }
        catch (Exception ex)
        {
            // Calisma kaydi ASLA "Running" olarak asili kalmamali; aksi halde
            // sonraki gun sonu denemeleri "zaten calisiyor" diye reddedilir.
            logger.LogError(ex, "Gün sonu beklenmedik şekilde sonlandı. Çalışma={RunId}", run.Id);

            run.MarkFailed(clock.UtcNow);
            await dbContext.SaveChangesAsync(CancellationToken.None);

            return Result.Failure<EndOfDayResult>(Error.Unexpected(
                "batch.eod.failed", $"Gün sonu tamamlanamadı: {ex.Message}"));
        }
    }

    private async Task<Result<EndOfDayResult>> ExecuteStepsAsync(
        EndOfDayRun run,
        DateOnly businessDate,
        Guid triggeredByUserId,
        CancellationToken cancellationToken)
    {
        // 1) Faiz tahakkuku
        var (interestOk, interestOutcome, interestSummary) =
            await RunStepAsync(run, InterestAccrualStep, async () =>
            {
                var result = await ledgerService.AccrueDailyInterestAsync(
                    businessDate, $"eod:{businessDate:yyyyMMdd}:interest", cancellationToken);

                if (result.IsFailure) return (false, result.Error.Message, (InterestAccrualSummary?)null);

                var summary = result.Value;
                var outcome = summary.WasIdempotentReplay
                    ? "Bu iş günü için faiz zaten tahakkuk ettirilmiş (idempotent atlama)."
                    : $"{summary.AccountsProcessed} hesaba toplam {summary.TotalAccrued:N2} {summary.Currency} faiz işlendi.";

                return (true, outcome, summary);
            }, cancellationToken);

        // 2) Mutabakat
        var (reconciliationOk, reconciliationOutcome, reconciliationReport) =
            await RunStepAsync(run, ReconciliationStep, async () =>
            {
                var result = await ledgerService.RunReconciliationAsync(businessDate, cancellationToken);
                if (result.IsFailure) return (false, result.Error.Message, (ReconciliationReport?)null);

                var report = result.Value;
                var outcome = report.IsClean
                    ? $"{report.JournalEntriesChecked} yevmiye kaydı dengede " +
                      $"(borç {report.TotalDebits:N2} = alacak {report.TotalCredits:N2}), " +
                      $"{report.AccountsChecked} hesabın projeksiyonu replay ile birebir."
                    : $"SAPMA: dengeli={report.IsBalanced}, {report.Mismatches.Count} hesapta fark. " +
                      string.Join(" | ", report.Mismatches.Take(5).Select(m => m.Description));

                // Mutabakat "temiz degil" ise adim BASARILIDIR (rapor uretildi) ama sonuc uyaridir.
                return (true, outcome, report);
            }, cancellationToken);

        // 3) Gunluk ozet raporu
        DailySummarySnapshot? snapshot = null;

        var (summaryOk, summaryOutcome, _) = await RunStepAsync(run, DailySummaryStep, async () =>
        {
            if (reconciliationReport is null)
                return (false, "Mutabakat sonucu olmadığı için özet üretilemedi.", (object?)null);

            snapshot = new DailySummarySnapshot(
                businessDate,
                reconciliationReport.JournalEntriesChecked,
                reconciliationReport.TotalDebits,
                reconciliationReport.TotalCredits,
                reconciliationReport.IsBalanced,
                reconciliationReport.AccountsChecked,
                reconciliationReport.Mismatches.Count,
                interestSummary?.AccountsProcessed ?? 0,
                interestSummary?.TotalAccrued ?? 0m,
                interestSummary?.Currency ?? "TRY",
                reconciliationReport.IsClean);

            var report = new DailySummaryReport(
                Guid.NewGuid(), businessDate, run.Id,
                snapshot.JournalEntryCount, snapshot.TotalDebits, snapshot.TotalCredits, snapshot.IsBalanced,
                snapshot.AccountCount, snapshot.MismatchCount, snapshot.InterestAccountsProcessed,
                snapshot.InterestAccrued, snapshot.Currency,
                BankOpsJson.Serialize(reconciliationReport.Mismatches), clock.UtcNow);

            dbContext.Reports.Add(report);
            await dbContext.SaveChangesAsync(cancellationToken);

            return (true, $"Rapor üretildi. Temiz mi: {(snapshot.IsClean ? "Evet" : "Hayır")}.", (object?)null);
        }, cancellationToken);

        run.Complete(clock.UtcNow);

        var steps = run.Steps
            .OrderBy(s => s.Sequence)
            .Select(s => new EndOfDayStepResult(s.Name, s.Succeeded, s.Outcome, s.DurationMs))
            .ToList();

        // Duyurular calismanin "Completed" isaretiyle AYNI transaction'a yazilir:
        // gun sonu bitti ama kimse haberdar olmadi durumu olusamaz.
        await eventBus.PublishAsync(new EndOfDayCompletedIntegrationEvent(
            run.Id, businessDate, run.Status, steps.Count, steps.Count(s => !s.Succeeded),
            run.Duration, triggeredByUserId), cancellationToken);

        if (reconciliationReport is not null)
        {
            await eventBus.PublishAsync(new ReconciliationCompletedIntegrationEvent(
                run.Id, businessDate, reconciliationReport.IsBalanced, reconciliationReport.TotalDebits,
                reconciliationReport.TotalCredits, reconciliationReport.Mismatches.Count), cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Gün sonu bitti. Durum={Status}, Süre={Duration}, Faiz={InterestOk}, Mutabakat={ReconOk}, Özet={SummaryOk}",
            run.Status, run.Duration, interestOk, reconciliationOk, summaryOk);

        _ = interestOutcome;
        _ = reconciliationOutcome;
        _ = summaryOutcome;

        return Result.Success(new EndOfDayResult(
            run.Id, businessDate, run.Status, run.Duration, steps, snapshot));
    }

    /// <summary>Tek bir adimi calistirir, suresini olcer ve sonucu kaydeder. Hata sonraki adimi engellemez.</summary>
    private async Task<(bool Succeeded, string Outcome, T? Payload)> RunStepAsync<T>(
        EndOfDayRun run,
        string stepName,
        Func<Task<(bool, string, T?)>> step,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        try
        {
            var (succeeded, outcome, payload) = await step();
            stopwatch.Stop();

            await PersistStepAsync(run, stepName, succeeded, outcome, stopwatch.Elapsed, cancellationToken);
            return (succeeded, outcome, payload);
        }
        catch (Exception ex)
        {
            stopwatch.Stop();
            logger.LogError(ex, "Gün sonu adımı başarısız: {StepName}", stepName);

            await PersistStepAsync(
                run, stepName, false, $"Beklenmeyen hata: {ex.Message}", stopwatch.Elapsed, cancellationToken);

            return (false, ex.Message, default);
        }
    }

    private async Task PersistStepAsync(
        EndOfDayRun run,
        string stepName,
        bool succeeded,
        string outcome,
        TimeSpan duration,
        CancellationToken cancellationToken)
    {
        var step = run.RecordStep(stepName, succeeded, outcome, duration, clock.UtcNow);

        // Adimi ACIKCA ekliyoruz. Navigation uzerinden kesfe birakmak, kimlik domain'de
        // uretildigi icin EF'in entity'yi "mevcut" sanip UPDATE uretmesine yol acabiliyor.
        dbContext.Steps.Add(step);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>
    /// Surec cokmesi gibi nedenlerle "Running" kalmis eski calismalari kapatir.
    /// Aksi halde tek bir hata, gun sonunun bir daha hic calismamasina sebep olurdu.
    /// </summary>
    private async Task CloseStaleRunsAsync(DateOnly businessDate, CancellationToken cancellationToken)
    {
        var staleThreshold = clock.UtcNow.AddHours(-1);

        var staleRuns = await dbContext.Runs
            .Where(r => r.BusinessDate == businessDate
                        && r.Status == EndOfDayStatus.Running
                        && r.StartedAtUtc < staleThreshold)
            .ToListAsync(cancellationToken);

        if (staleRuns.Count == 0) return;

        foreach (var stale in staleRuns)
        {
            stale.MarkFailed(clock.UtcNow);
            logger.LogWarning(
                "Takılıp kalmış gün sonu çalışması kapatıldı: {RunId} (başlangıç {StartedAt})",
                stale.Id, stale.StartedAtUtc);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
