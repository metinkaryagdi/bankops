using BankOps.Modules.Notification.Infrastructure;
using BankOps.Modules.Notification.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Notification;
using BankOps.Shared.Contracts.Retention;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Modules.Notification;

/// <summary>
/// Gercek zamanli bildirim + kullanici bazli gelen kutusu.
/// <para>
/// Modul artik DURUMSUZ DEGILDIR: yayin anlik, kayit kalicidir. Baglantisi kopan
/// kullanicinin kacirdigi bildirimi gorebilmesi icin bir okuma modeli sart oldu.
/// Tutulan sey isin KENDISI degil, "kim ne zaman haberdar edildi" bilgisidir —
/// bekleyen isler hala Approval/Compliance uclarindan sorgulanir.
/// </para>
/// </summary>
public sealed class NotificationModule : IModule
{
    public string Name => BankOpsModules.Notification;

    public string Schema => BankOpsSchemas.Notification;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        services.AddSignalR();
        services.AddModuleDbContext<NotificationDbContext>(configuration, Schema);
        services.AddScoped<INotificationDispatcher, SignalRNotificationDispatcher>();

        // Kendi verisinin ne kadar saklanacagini modul soyler; batch tarafi yalnizca calistirir.
        services.AddScoped<IRetentionPolicy, NotificationRetentionPolicy>();
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (!configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true)) return;

        var dbContext = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        await dbContext.Database.MigrateAsync(cancellationToken);
    }

    /// <summary>Host, hub'i kaydetmek icin bunu cagirir — endpoint yolu modulun kendi bilgisidir.</summary>
    public static void MapHubs(IEndpointRouteBuilder endpoints) =>
        endpoints.MapHub<OperationsHub>(OperationsHub.HubPath);
}
