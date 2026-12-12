using BankOps.Shared.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.Shared.Infrastructure.Persistence;

public static class ModulePersistenceExtensions
{
    public const string ConnectionStringName = "BankOps";

    public static string GetBankOpsConnectionString(this IConfiguration configuration) =>
        configuration.GetConnectionString(ConnectionStringName)
        ?? throw new InvalidOperationException(
            $"'{ConnectionStringName}' bağlantı dizesi bulunamadı. appsettings.json > ConnectionStrings bölümüne ekleyin.");

    /// <summary>
    /// Modul basina DbContext kaydi. Her modul KENDI schema'sinda kendi migration gecmisini tutar
    /// (<c>{schema}.__ef_migrations_history</c>) — boylece moduller birbirinin migration'ini bozmaz
    /// ve ileride ayri bir veritabanina tasinabilir.
    /// <para>
    /// Ayrica outbox eslemesi ve interceptor'u BURADA merkezi olarak baglanir: bir modulun
    /// "outbox'a katilmayi unutmasi" mumkun degildir.
    /// </para>
    /// </summary>
    public static IServiceCollection AddModuleDbContext<TContext>(
        this IServiceCollection services,
        IConfiguration configuration,
        string schema)
        where TContext : DbContext
    {
        var connectionString = configuration.GetBankOpsConnectionString();

        services.AddDbContext<TContext>((serviceProvider, options) =>
        {
            options.UseNpgsql(connectionString, npgsql =>
            {
                npgsql.MigrationsHistoryTable("__ef_migrations_history", schema);
                npgsql.EnableRetryOnFailure(3);
            });
            options.UseSnakeCaseNamingConvention();

            // Outbox tablosu tum modul modellerine merkezi olarak eklenir (migration'lardan haric).
            options.ReplaceService<IModelCustomizer, OutboxModelCustomizer>();

            // Sira onemli: outbox interceptor'u SavingChanges'te satirlari AYNI transaction'a ekler,
            // domain event interceptor'u SavedChanges'te modul ici event'leri dagitir.
            options.AddInterceptors(
                serviceProvider.GetRequiredService<OutboxSaveChangesInterceptor>(),
                serviceProvider.GetRequiredService<DomainEventDispatchInterceptor>());
        });

        return services;
    }
}
