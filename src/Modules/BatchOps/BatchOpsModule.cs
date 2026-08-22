using BankOps.Modules.BatchOps.Application;
using BankOps.Modules.BatchOps.Infrastructure.Jobs;
using BankOps.Modules.BatchOps.Infrastructure.Persistence;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Quartz;

namespace BankOps.Modules.BatchOps;

/// <summary>
/// Gun sonu / batch operasyonlari. Isin kendisini YAPMAZ, sirasini yonetir ve sonucu kaydeder.
/// </summary>
public sealed class BatchOpsModule : IModule
{
    public string Name => BankOpsModules.BatchOps;

    public string Schema => BankOpsSchemas.BatchOps;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<BatchOpsDbContext>(configuration, Schema);
        services.AddScoped<EndOfDayOrchestrator>();
        services.AddScoped<RetentionOrchestrator>();

        var endOfDayCron = configuration.GetValue<string>("BankOps:Batch:EndOfDayCron") ?? "0 0 23 * * ?";

        // Temizlik gun sonundan SONRA calisir (03:00): gun sonu raporu, o gunun
        // verisi henuz tam yerindeyken uretilmis olur.
        var retentionCron = configuration.GetValue<string>("BankOps:Batch:RetentionCron") ?? "0 0 3 * * ?";
        var enableScheduler = configuration.GetValue("BankOps:Batch:EnableScheduler", true);

        services.AddQuartz(quartz =>
        {
            // Job'lar her zaman kayitli olur; sadece TETIKLEYICI opsiyoneldir.
            // Boylece scheduler kapaliyken bile elle tetikleme yolu ayni kodu kullanir.
            quartz.AddJob<EndOfDayJob>(job => job.WithIdentity(EndOfDayJob.Key).StoreDurably());
            quartz.AddJob<DailyInterestAccrualJob>(job => job.WithIdentity(DailyInterestAccrualJob.Key).StoreDurably());
            quartz.AddJob<ReconciliationJob>(job => job.WithIdentity(ReconciliationJob.Key).StoreDurably());
            quartz.AddJob<RetentionJob>(job => job.WithIdentity(RetentionJob.Key).StoreDurably());

            if (!enableScheduler) return;

            quartz.AddTrigger(trigger => trigger
                .ForJob(EndOfDayJob.Key)
                .WithIdentity("end-of-day-trigger", "bankops")
                .WithCronSchedule(endOfDayCron));

            quartz.AddTrigger(trigger => trigger
                .ForJob(RetentionJob.Key)
                .WithIdentity("retention-trigger", "bankops")
                .WithCronSchedule(retentionCron));
        });

        services.AddQuartzHostedService(options => options.WaitForJobsToComplete = true);
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (!configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true)) return;

        var dbContext = scope.ServiceProvider.GetRequiredService<BatchOpsDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
    }
}
