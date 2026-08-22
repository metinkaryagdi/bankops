using System.Globalization;
using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Events;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace BankOps.Modules.Compliance.Tests.Infrastructure;

/// <summary>
/// Dosyasiz SQLite uzerinde gercek <see cref="ComplianceDbContext"/>.
/// <para>
/// KARAR NOTU: Kural motoru saf fonksiyondur ve veritabani istemez; ancak "ayni hesap + ayni
/// kural icin ikinci acik kayit acilmaz" karari tarama handler'inda yasar. Bu tek kural icin
/// Testcontainers kaldirmak testi saniyelere tasirdi. Dogrulanan sey PostgreSQL lehcesi degil,
/// handler'in KARARI oldugu icin dosyasiz SQLite yeterlidir — gercek boru hatti zaten
/// BankOps.IntegrationTests'te gercek PostgreSQL ile kosuyor.
/// </para>
/// </summary>
internal sealed class ComplianceTestDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public ComplianceTestDatabase()
    {
        _connection = new SqliteConnection("Data Source=:memory:");
        _connection.Open();

        var options = new DbContextOptionsBuilder<ComplianceDbContext>()
            .UseSqlite(_connection)
            .ReplaceService<IModelCustomizer, SqliteFriendlyModelCustomizer>()
            .Options;

        Context = new ComplianceDbContext(options);
        Context.Database.EnsureCreated();
    }

    public ComplianceDbContext Context { get; }

    public void Dispose()
    {
        Context.Dispose();
        _connection.Dispose();
    }
}

/// <summary>
/// Modeli SQLite'in eksiklerine uyarlar. Iki nokta:
/// <list type="bullet">
/// <item>Optimistic concurrency token'ini (<c>xmin</c>) yalnizca PostgreSQL uretebilir;
/// SQLite'ta sutunun store-generated kalmasi INSERT'i kirar.</item>
/// <item>SQLite'in <c>DateTimeOffset</c> icin siralanabilir yerli tipi yoktur, bu yuzden
/// EF karsilastirma operatorlerini ceviremez. UTC ISO-8601 metnine cevrilince siralama
/// leksikografik olarak dogru calisir.</item>
/// </list>
/// Ikisi de test kapsamini daraltmaz: burada dogrulanan sey SQL lehcesi degil handler'in KARARI.
/// </summary>
internal sealed class SqliteFriendlyModelCustomizer(ModelCustomizerDependencies dependencies)
    : RelationalModelCustomizer(dependencies)
{
    private static readonly ValueConverter<DateTimeOffset, string> SortableUtcText = new(
        value => value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
        text => DateTimeOffset.Parse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));

    public override void Customize(ModelBuilder modelBuilder, DbContext context)
    {
        base.Customize(modelBuilder, context);

        foreach (var entityType in modelBuilder.Model.GetEntityTypes())
        {
            foreach (var property in entityType.GetProperties())
            {
                if (property.IsConcurrencyToken)
                {
                    property.IsConcurrencyToken = false;
                    property.ValueGenerated = ValueGenerated.Never;
                }

                if (property.ClrType == typeof(DateTimeOffset) || property.ClrType == typeof(DateTimeOffset?))
                {
                    property.SetValueConverter(SortableUtcText);
                }
            }
        }
    }
}

/// <summary>Yayinlanan integration event'leri biriktiren sahte bus.</summary>
internal sealed class RecordingEventBus : IEventBus
{
    private readonly List<IIntegrationEvent> _published = [];

    public IReadOnlyList<IIntegrationEvent> Published => _published;

    public Task PublishAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        _published.Add(integrationEvent);
        return Task.CompletedTask;
    }

    public Task PublishAsync(
        IEnumerable<IIntegrationEvent> integrationEvents,
        CancellationToken cancellationToken = default)
    {
        _published.AddRange(integrationEvents);
        return Task.CompletedTask;
    }
}
