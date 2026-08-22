using BankOps.Modules.BatchOps.Application;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.Extensions.Logging;
using Quartz;

namespace BankOps.Modules.BatchOps.Infrastructure.Jobs;

/// <summary>
/// Zamanlanmis gun sonu. <c>[DisallowConcurrentExecution]</c> onemlidir:
/// gun sonu iki kez ust uste calisirsa faiz iki kez tahakkuk etmeye calisir.
/// (Idempotency zaten korur ama isin hic baslamamasi daha temizdir.)
/// </summary>
[DisallowConcurrentExecution]
internal sealed class EndOfDayJob(
    EndOfDayOrchestrator orchestrator,
    IClock clock,
    ILogger<EndOfDayJob> logger)
    : IJob
{
    public static readonly JobKey Key = new("end-of-day", "bankops");

    public async Task Execute(IJobExecutionContext context)
    {
        // Gun sonu, KAPANAN gunu isler: gece 23:00'te calisiyorsa bugunu kapatir.
        var businessDate = clock.BusinessDate;

        logger.LogInformation("Zamanlanmis gun sonu tetiklendi. Tarih={BusinessDate}", businessDate);

        var result = await orchestrator.RunAsync(
            businessDate, SystemUser.SystemUserId, isManual: false, context.CancellationToken);

        if (result.IsFailure)
            logger.LogError("Zamanlanmis gun sonu basarisiz: {Error}", result.Error);
    }
}

/// <summary>
/// Yalnizca faiz tahakkuku. Gun sonu icinde de calisir; ayri job olmasinin sebebi
/// operasyonun gerektiginde tek adimi yeniden calistirabilmesidir (idempotent oldugu icin guvenli).
/// </summary>
[DisallowConcurrentExecution]
internal sealed class DailyInterestAccrualJob(
    ILedgerService ledgerService,
    IClock clock,
    ILogger<DailyInterestAccrualJob> logger)
    : IJob
{
    public static readonly JobKey Key = new("daily-interest-accrual", "bankops");

    public async Task Execute(IJobExecutionContext context)
    {
        var businessDate = clock.BusinessDate;

        var result = await ledgerService.AccrueDailyInterestAsync(
            businessDate, $"job:{businessDate:yyyyMMdd}:interest", context.CancellationToken);

        if (result.IsFailure)
        {
            logger.LogError("Faiz tahakkuku basarisiz: {Error}", result.Error);
            return;
        }

        logger.LogInformation(
            "Faiz tahakkuku: {Count} hesap, {Total} {Currency} (tekrar mi: {Replay})",
            result.Value.AccountsProcessed, result.Value.TotalAccrued,
            result.Value.Currency, result.Value.WasIdempotentReplay);
    }
}

/// <summary>
/// Saklama politikalari. Gun sonundan AYRI bir job'dir ve bilincli olarak gun sonu
/// adimlarina eklenmedi: temizlik, gun sonu raporunun dogrulugu icin gerekli degildir.
/// Gun sonunun icine konsaydi bir silme hatasi mutabakat raporunu geciktirir ya da
/// "uyarili tamamlandi" gosterirdi — operasyona yanlis sinyal.
/// </summary>
[DisallowConcurrentExecution]
internal sealed class RetentionJob(
    RetentionOrchestrator orchestrator,
    ILogger<RetentionJob> logger)
    : IJob
{
    public static readonly JobKey Key = new("retention", "bankops");

    public async Task Execute(IJobExecutionContext context)
    {
        var result = await orchestrator.RunAsync(context.CancellationToken);

        logger.LogInformation(
            "Saklama calismasi bitti. Toplam silinen={Total}, politika={Count}, basarisiz={Failed}",
            result.TotalRemoved, result.Policies.Count, result.Policies.Count(p => !p.Succeeded));
    }
}

/// <summary>Bagimsiz mutabakat kontrolu — gun icinde de calistirilabilir (salt-okunur).</summary>
[DisallowConcurrentExecution]
internal sealed class ReconciliationJob(
    ILedgerService ledgerService,
    IClock clock,
    ILogger<ReconciliationJob> logger)
    : IJob
{
    public static readonly JobKey Key = new("reconciliation", "bankops");

    public async Task Execute(IJobExecutionContext context)
    {
        var result = await ledgerService.RunReconciliationAsync(clock.BusinessDate, context.CancellationToken);

        if (result.IsFailure)
        {
            logger.LogError("Mutabakat calistirilamadi: {Error}", result.Error);
            return;
        }

        var report = result.Value;

        if (report.IsClean)
        {
            logger.LogInformation(
                "Mutabakat temiz. {Entries} yevmiye, borc {Debits} = alacak {Credits}.",
                report.JournalEntriesChecked, report.TotalDebits, report.TotalCredits);
        }
        else
        {
            logger.LogError(
                "MUTABAKAT SAPMASI. Dengeli={IsBalanced}, sapan hesap={MismatchCount}",
                report.IsBalanced, report.Mismatches.Count);
        }
    }
}
