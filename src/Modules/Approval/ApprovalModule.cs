using BankOps.Modules.Approval.Application;
using BankOps.Modules.Approval.Infrastructure;
using BankOps.Modules.Approval.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Modules.Approval;

/// <summary>
/// Domain-agnostik maker-checker motoru. Ledger, Loan ve Compliance bu modulu
/// <see cref="IApprovalService"/> uzerinden kullanir; motor onlarin domain'ini bilmez.
/// </summary>
public sealed class ApprovalModule : IModule
{
    public string Name => BankOpsModules.Approval;

    public string Schema => BankOpsSchemas.Approval;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<ApprovalDbContext>(configuration, Schema);
        services.AddScoped<ApprovalPolicy>();
        services.AddScoped<IApprovalService, ApprovalService>();
        services.AddScoped<ApprovalSeeder>();
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true))
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<ApprovalDbContext>();
            await dbContext.Database.MigrateAsync(cancellationToken);
        }

        // Onay kurallari demo verisi degil, sistemin calismasi icin GEREKLI baslangic verisidir;
        // bu yuzden SeedDemoData bayragindan bagimsiz olarak yuklenir.
        var seeder = scope.ServiceProvider.GetRequiredService<ApprovalSeeder>();
        await seeder.SeedAsync(cancellationToken);
    }
}
