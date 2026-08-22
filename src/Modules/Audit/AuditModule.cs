using BankOps.Modules.Audit.Application;
using BankOps.Modules.Audit.Infrastructure;
using BankOps.Modules.Audit.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Audit;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BankOps.Modules.Audit;

/// <summary>
/// Degistirilemez denetim izi. Diger modullerin event'lerini dinler; onlar audit'i bilmez.
/// </summary>
public sealed class AuditModule : IModule
{
    public string Name => BankOpsModules.Audit;

    public string Schema => BankOpsSchemas.Audit;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddModuleDbContext<AuditDbContext>(configuration, Schema);
        services.AddScoped<IAuditRecorder, AuditRecorder>();

        // Acik generic handler kaydi: .NET DI generic kisitlari degerlendirdigi icin
        // bu handler'lar yalnizca IIntegrationEvent / IDomainEvent tureyen bildirimlerde calisir.
        //
        // TryAddEnumerable (AddTransient degil): MediatR'in assembly taramasi bu handler'lari
        // zaten kaydetmis olabilir. Duz AddTransient ikinci bir kayit ekler ve HER OLAY
        // AUDIT'E IKI KEZ YAZILIR. TryAddEnumerable (servis tipi, implementasyon tipi) ciftini
        // tekillestirdigi icin kayit sirasindan bagimsiz olarak tek kayit garantilenir.
        services.TryAddEnumerable(
            ServiceDescriptor.Transient(typeof(INotificationHandler<>), typeof(IntegrationEventAuditHandler<>)));
        services.TryAddEnumerable(
            ServiceDescriptor.Transient(typeof(INotificationHandler<>), typeof(DomainEventAuditHandler<>)));
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (!configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true)) return;

        var dbContext = scope.ServiceProvider.GetRequiredService<AuditDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
    }
}
