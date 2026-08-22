using BankOps.Modules.Loan.Application.Scoring;
using BankOps.Modules.Loan.Infrastructure.Persistence;
using BankOps.Modules.Loan.Infrastructure.Scoring;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Modules.Loan;

public sealed class LoanModule : IModule
{
    public string Name => BankOpsModules.Loan;

    public string Schema => BankOpsSchemas.Loan;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<LoanDbContext>(configuration, Schema);

        // Skorlama stratejisi DI ile degistirilebilir. Kural tabanli strateji SAMPIYONDUR
        // (uretimde kanitlanmis taban cizgisi) ve varsayilan olarak AKTIFTIR; ML.NET tabanli
        // strateji "meydan okuyucu" olarak kayitlidir ama yalnizca yapilandirmayla acikca
        // devreye alinir. Ikisi de tekil (Singleton) kaydedilir ki MlNetRiskScoringStrategy
        // her skorlamada sampiyonu AYRICA cagirip karsilastirmasini loglayabilsin
        // (bkz. MlNetRiskScoringStrategy karar notu — champion/challenger).
        services.AddSingleton<RuleBasedRiskScoringStrategy>();
        services.AddSingleton<MlNetRiskScoringStrategy>();

        var useMlNetScoring = configuration.GetValue("BankOps:Loan:UseMlNetScoring", false);
        services.AddSingleton<IRiskScoringStrategy>(sp => useMlNetScoring
            ? sp.GetRequiredService<MlNetRiskScoringStrategy>()
            : sp.GetRequiredService<RuleBasedRiskScoringStrategy>());

        services.AddScoped<LoanSeeder>();
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true))
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<LoanDbContext>();
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        if (configuration.GetValue("BankOps:SeedDemoData", true))
        {
            var seeder = scope.ServiceProvider.GetRequiredService<LoanSeeder>();
            await seeder.SeedAsync(cancellationToken);
        }
    }
}
