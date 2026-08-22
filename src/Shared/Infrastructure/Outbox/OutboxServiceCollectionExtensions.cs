using BankOps.Shared.Contracts.Retention;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Shared.Infrastructure.Outbox;

public static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// Transactional outbox'i kaydeder ve <see cref="IEventBus"/> implementasyonu olarak
    /// <see cref="OutboxEventBus"/>'i devreye alir. Moduller bu cagriyi GORMEZ.
    /// </summary>
    public static IServiceCollection AddBankOpsOutbox(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<OutboxOptions>(configuration.GetSection(OutboxOptions.SectionName));

        services.AddDbContext<OutboxDbContext>(options => options
            .UseNpgsql(configuration.GetBankOpsConnectionString(), npgsql => npgsql.EnableRetryOnFailure(3)));

        services.AddSingleton<IOutboxSignal, OutboxSignal>();
        services.AddSingleton<IntegrationEventTypeResolver>();

        services.AddScoped<IOutboxWriter, OutboxWriter>();
        services.AddScoped<IOutboxFlusher, OutboxFlusher>();
        services.AddScoped<OutboxSaveChangesInterceptor>();
        services.AddScoped<OutboxSchemaInitializer>();

        services.AddScoped<IEventBus, OutboxEventBus>();

        // Outbox bir modul degil altyapidir; saklama politikasini da kendisi kaydeder.
        services.AddScoped<IRetentionPolicy, OutboxRetentionPolicy>();

        services.AddHostedService<OutboxDispatcher>();

        return services;
    }

    /// <summary>Outbox tablosunu olusturur. Moduller baslatilmadan ONCE cagrilmalidir.</summary>
    public static async Task InitializeBankOpsOutboxAsync(
        this IServiceProvider serviceProvider,
        CancellationToken cancellationToken = default)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var initializer = scope.ServiceProvider.GetRequiredService<OutboxSchemaInitializer>();
        await initializer.InitializeAsync(cancellationToken);
    }
}
