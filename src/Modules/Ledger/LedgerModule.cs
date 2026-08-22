using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Modules.Ledger.Infrastructure.Documents;
using BankOps.Modules.Ledger.Infrastructure.Projections;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Modularity;
using JasperFx;
using JasperFx.Events;
using JasperFx.Events.Projections;
using Marten;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace BankOps.Modules.Ledger;

/// <summary>
/// Cift tarafli, event-sourced defter. Tek EF Core KULLANMAYAN modul.
/// <para>
/// NEDEN SADECE BURADA EVENT SOURCING: Defterde "su anki bakiye" turetilmis bir bilgidir;
/// asil gercek, hesabin basindan beri olan hareketlerdir. Denetim, mutabakat ve
/// "3 hafta once bu bakiye nasil olustu" sorusu ancak degismez bir olay akisiyla cevaplanir.
/// Diger modullerde (kullanici, kredi basvurusu, onay talebi) boyle bir zorunluluk yoktur;
/// oralarda event sourcing sadece maliyet olurdu — bu yuzden klasik EF Core kullaniliyor.
/// </para>
/// </summary>
public sealed class LedgerModule : IModule
{
    public string Name => BankOpsModules.Ledger;

    public string Schema => BankOpsSchemas.Ledger;

    public void RegisterServices(IServiceCollection services, IConfiguration configuration)
    {
        var connectionString = configuration.GetBankOpsConnectionString();

        services.AddMarten(options =>
        {
            options.Connection(connectionString);

            // Event store ve belgeler modulun kendi schema'sinda kalir.
            options.DatabaseSchemaName = BankOpsSchemas.Ledger;
            options.Events.DatabaseSchemaName = BankOpsSchemas.Ledger;
            options.Events.StreamIdentity = StreamIdentity.AsGuid;

            // Inline: event append ile ayni transaction'da guncellenir (bkz. AccountSummaryProjection).
            // KARAR NOTU — LedgerTransaction ASYNC'e DENENDI ve GERI ALINDI: bkz. README
            // "Bilinen sınırlar ve karar notları" — Marten'in async daemon'u bu uygulamanin
            // idempotency deseninin (kasitli transaction rollback'leri) urettigi sequence
            // bosluklarinda kalici olarak takilabiliyor (JasperFx.Events.Daemon.
            // ProgressionProgressOutOfOrderException, entegrasyon testleriyle tekrarlanabilir
            // sekilde gozlemlendi). Inline'da bu risk STRUKTUREL olarak yok.
            options.Projections.Add<AccountSummaryProjection>(ProjectionLifecycle.Inline);
            options.Projections.Add<LedgerTransactionProjection>(ProjectionLifecycle.Inline);

            options.Schema.For<AccountSummary>()
                .Index(a => a.AccountNumber, i => i.IsUnique = true)
                .Index(a => a.BranchId)
                .Index(a => a.GlCode);

            options.Schema.For<LedgerTransaction>()
                .Index(t => t.AccountId)
                .Index(t => t.TransactionId)
                .Index(t => t.OccurredAtUtc);

            options.Schema.For<JournalEntryRecord>()
                .Index(j => j.BusinessDate)
                .Index(j => j.BranchId);

            options.Schema.For<ProcessedRequest>();

            // Doviz kuru tablosu: event-sourced degil, duz bir Marten belgesi (bkz. ExchangeRate).
            options.Schema.For<ExchangeRate>();

            options.AutoCreateSchemaObjects = configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true)
                ? AutoCreate.CreateOrUpdate
                : AutoCreate.None;
        })
        .UseLightweightSessions();

        services.AddSingleton(new LedgerConnection(connectionString));

        services.AddScoped<LedgerWorkspace>();

        // Ledger'in Compliance'a TEK bagi: sozlesmedeki IComplianceGateway (salt-okunur sorgu).
        services.AddScoped<Application.ComplianceGuard>();
        services.AddScoped<IAccountNumberGenerator, AccountNumberGenerator>();
        services.AddScoped<ILedgerService, LedgerService>();
        services.AddScoped<LedgerSeeder>();
    }

    public async Task InitializeAsync(IServiceProvider serviceProvider, CancellationToken cancellationToken)
    {
        await using var scope = serviceProvider.CreateAsyncScope();
        var configuration = scope.ServiceProvider.GetRequiredService<IConfiguration>();

        if (configuration.GetValue("BankOps:ApplyMigrationsOnStartup", true))
        {
            var store = scope.ServiceProvider.GetRequiredService<IDocumentStore>();
            await store.Storage.ApplyAllConfiguredChangesToDatabaseAsync();

            // Hesap numarasi sequence'i Marten'in sema yonetiminin disindadir; acikca kurulur
            // (bkz. AccountNumberGenerator > KARAR NOTU).
            await CreateAccountNumberSequenceAsync(
                scope.ServiceProvider.GetRequiredService<LedgerConnection>(), cancellationToken);
        }

        if (configuration.GetValue("BankOps:SeedDemoData", true))
        {
            var seeder = scope.ServiceProvider.GetRequiredService<LedgerSeeder>();
            await seeder.SeedAsync(cancellationToken);
        }
    }

    private static async Task CreateAccountNumberSequenceAsync(
        LedgerConnection connection,
        CancellationToken cancellationToken)
    {
        await using var dbConnection = new NpgsqlConnection(connection.ConnectionString);
        await dbConnection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand(AccountNumberGenerator.CreateSequenceSql, dbConnection);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }
}
