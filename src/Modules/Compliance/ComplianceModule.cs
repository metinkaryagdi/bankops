using BankOps.Modules.Compliance.Domain.Rules;
using BankOps.Modules.Compliance.Infrastructure;
using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Retention;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Modules.Compliance;

/// <summary>
/// AML/uyum. Ledger'in para hareketi event'lerini dinler, kural motorundan gecirir,
/// supheli olanlari uyum uzmaninin kuyruguna dusurur.
/// </summary>
public sealed class ComplianceModule : IModule
{
    public string Name => BankOpsModules.Compliance;

    public string Schema => BankOpsSchemas.Compliance;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<ComplianceDbContext>(configuration, Schema);

        services.Configure<AmlRuleOptions>(configuration.GetSection(AmlRuleOptions.SectionName));

        // Kurallar bagimsiz kayitlar: yeni kural eklemek tek satir.
        services.AddSingleton<IAmlRule, DailyOutgoingLimitRule>();
        services.AddSingleton<IAmlRule, TransactionVelocityRule>();
        services.AddSingleton<IAmlRule, RoundAmountRule>();
        services.AddSingleton<IAmlRule, StructuringRule>();

        services.AddScoped<IComplianceGateway, ComplianceGateway>();
        services.AddScoped<ComplianceSeeder>();

        // Kendi verisinin ne kadar saklanacagini modul soyler; batch tarafi yalnizca calistirir.
        services.AddScoped<IRetentionPolicy, ComplianceRetentionPolicy>();
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true))
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ComplianceDbContext>();
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        if (configuration.GetValue("BankOps:SeedDemoData", true))
        {
            var seeder = scope.ServiceProvider.GetRequiredService<ComplianceSeeder>();
            await seeder.SeedAsync(cancellationToken);
        }
    }
}
