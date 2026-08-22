using BankOps.Shared.Contracts.Ledger;
using MediatR;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Testcontainers.PostgreSql;

namespace BankOps.IntegrationTests.Infrastructure;

/// <summary>
/// Gercek PostgreSQL 16 (Testcontainers) uzerinde uygulamanin TAMAMINI ayaga kaldirir:
/// EF migration'lari, Marten semasi, demo seed'i, Quartz kayitlari, outbox dispatcher'i.
/// <para>
/// Domain testleri veritabanina hic dokunmaz ve milisaniyeler surer; bu proje ise tam tersi
/// soruyu sorar: <b>parcalar birlikte gercekten calisiyor mu?</b> Modul sinirlarinin
/// arkasindaki davranis ancak burada kanitlanabilir.
/// </para>
/// </summary>
public sealed class BankOpsApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder()
        .WithImage("postgres:16-alpine")
        .WithDatabase("bankops")
        .WithUsername("bankops")
        .WithPassword("bankops")
        .Build();

    public string ConnectionString => _postgres.GetConnectionString();

    /// <summary>
    /// TUZAK: <c>Program.cs</c> servisleri kaydederken baglanti dizesini <b>builder asamasinda</b>
    /// okur (<c>AddModuleDbContext</c>, Marten, outbox). <c>WebApplicationFactory</c>'nin
    /// <c>ConfigureAppConfiguration</c> geri cagrisi ise ancak <c>builder.Build()</c> sirasinda
    /// uygulanir — yani COK GEC. Sonuc: moduller gelistirme veritabanina, outbox container'a
    /// yazar ve testler sessizce yanlis veritabanina bakar.
    /// <para>
    /// Bu yuzden ayarlar, host hic olusturulmadan ONCE ortam degiskeni olarak verilir;
    /// <c>WebApplicationBuilder</c> varsayilan olarak ortam degiskenlerini okur.
    /// </para>
    /// </summary>
    /// <summary>
    /// Uretimdeki 8 yerine 4: "mesaj gercekten dead letter'a dusuyor mu" sorusunu soran test,
    /// varsayilan degerle ustel geri cekilme yuzunden ~10 saniye beklerdi. Dogrulanan davranis
    /// (deneme hakki bitince <c>Abandoned</c>) sayidan bagimsizdir; sayi yalnizca suredir.
    /// </summary>
    public const int MaxOutboxAttempts = 4;

    private static readonly Dictionary<string, string> HostSettings = new()
    {
        // Zamanlanmis gun sonu testleri bozmasin; tetikleme elle yapilir.
        ["BankOps__Batch__EnableScheduler"] = "false",

        // Teslim gecikmesi testleri yavaslatmasin (sinyal zaten aninda uyandiriyor).
        ["BankOps__Outbox__PollInterval"] = "00:00:00.250",
        ["BankOps__Outbox__BaseBackoff"] = "00:00:00.250",
        ["BankOps__Outbox__MaxBackoff"] = "00:00:02",
        ["BankOps__Outbox__MaxAttempts"] = "4",

        // Paylasilan host'ta hiz siniri KAPALI: onlarca test ayni "IP"den (WebApplicationFactory
        // icinde adres yoktur) ve ayni kullanicilarla yuzlerce istek atar; acik birakmak testleri
        // birbirine bagimli kilardi. Sinirin KENDISI ayri bir host'ta dogrulanir
        // (bkz. RateLimitingTests) — orada limit bilerek dustur ve 429 sozlesmesi olculur.
        ["BankOps__RateLimiting__Enabled"] = "false"
    };

    public async Task InitializeAsync()
    {
        await _postgres.StartAsync();

        Environment.SetEnvironmentVariable("ConnectionStrings__BankOps", _postgres.GetConnectionString());
        foreach (var (key, value) in HostSettings) Environment.SetEnvironmentVariable(key, value);

        // Ilk istek uygulamayi baslatir (migration + Marten semasi + demo seed burada calisir).
        using var client = CreateClient();
        using var response = await client.GetAsync("/health");
        response.EnsureSuccessStatusCode();
    }

    async Task IAsyncLifetime.DisposeAsync()
    {
        await base.DisposeAsync();
        await _postgres.DisposeAsync();

        Environment.SetEnvironmentVariable("ConnectionStrings__BankOps", null);
        foreach (var key in HostSettings.Keys) Environment.SetEnvironmentVariable(key, null);
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");

        builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Serilog:MinimumLevel:Default"] = "Warning"
            }));

        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning));

        // Yeniden deneme testinin ihtiyac duydugu "kasitli patlayan" tuketici.
        // Isaretli olmayan event'lerde hicbir sey yapmaz.
        builder.ConfigureServices(services =>
            services.AddScoped<INotificationHandler<AccountUnfrozenIntegrationEvent>, FlakyConsumer>());
    }
}

[CollectionDefinition(Name)]
public sealed class BankOpsCollection : ICollectionFixture<BankOpsApiFactory>
{
    public const string Name = "bankops-api";
}
