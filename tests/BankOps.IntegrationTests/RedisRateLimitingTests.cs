using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Testcontainers.Redis;

namespace BankOps.IntegrationTests;

/// <summary>
/// Dagitik hiz sinirlayici (<c>BankOps:RateLimiting:Backend=Redis</c>) GERCEK bir Redis
/// container'ina karsi dogrulanir — mock degil, bu projenin geri kalaniyla AYNI felsefe
/// (Testcontainers.PostgreSql'in Redis esdegeri).
/// <para>
/// Sorulan sorular: (1) Redis backend'i secilince sinir GERCEKTEN calisiyor mu ve InMemory
/// ile AYNI 429 sozlesmesini mi uretiyor, (2) Redis'e erisilemedigi durumda istek
/// FAIL-OPEN mi geciyor (bkz. <c>RedisFixedWindowRateLimiter</c> KARAR NOTU — hiz sinirlayici
/// coktu diye banka islemleri kesilmemeli).
/// </para>
/// <para>
/// Coklu UYGULAMA ORNEGININ ayni Redis sayacini GERCEKTEN paylastigi (iki bagimsiz
/// <c>WebApplicationFactory</c> host'u + ayni Redis) burada DEGIL, <see cref="RedisMultiInstanceRateLimitingTests"/>
/// icinde ayrica kanitlanir — bu sinif yalnizca "tek host Redis'e dogru komutlari uretiyor
/// mu" ve "erisilemezse fail-open mu" sorularini sorar.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class RedisRateLimitingTests(BankOpsApiFactory factory) : IAsyncLifetime
{
    private const string ExpectedErrorCode = "api.rate_limit.exceeded";

    /// <summary>Bkz. RateLimitingTests — var olmayan kullanici, gercek demo hesaplarini kilitlemez.</summary>
    private const string NonExistentUser = "hiz-siniri-redis-testi-kullanicisi";

    private readonly RedisContainer _redis = new RedisBuilder().WithImage("redis:7-alpine").Build();

    public Task InitializeAsync() => _redis.StartAsync();

    public Task DisposeAsync() => _redis.DisposeAsync().AsTask();

    private WebApplicationFactory<Program> WithRedisLimits(
        int authenticationPermits, string? connectionStringOverride = null) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Sema ve demo verisi paylasilan host tarafindan zaten kuruldu.
                ["BankOps:ApplyMigrationsOnStartup"] = "false",
                ["BankOps:SeedDemoData"] = "false",
                ["BankOps:Outbox:EnableDispatcher"] = "false",

                ["BankOps:RateLimiting:Enabled"] = "true",
                ["BankOps:RateLimiting:Backend"] = "Redis",
                ["BankOps:RateLimiting:Redis:ConnectionString"] =
                    connectionStringOverride ?? _redis.GetConnectionString(),
                ["BankOps:RateLimiting:Global:PermitLimit"] = "10000",
                ["BankOps:RateLimiting:Global:Window"] = "00:01:00",
                ["BankOps:RateLimiting:Authentication:PermitLimit"] = authenticationPermits.ToString(),
                ["BankOps:RateLimiting:Authentication:Window"] = "00:01:00",
                ["BankOps:RateLimiting:MoneyMovement:PermitLimit"] = "10000",
                ["BankOps:RateLimiting:MoneyMovement:Window"] = "00:01:00"
            })));

    private static Task<HttpResponseMessage> LoginAsync(HttpClient http, string userName, string password) =>
        http.PostAsJsonAsync($"{BankOpsClient.ApiRoot}/auth/login", new { userName, password });

    [Fact]
    public async Task Redis_backend_secilince_sinir_gercekten_calisir_ve_ayni_sozlesmeyi_uretir()
    {
        await using var host = WithRedisLimits(authenticationPermits: 3);

        // Konfigurasyon secimi dogru limiter'i kurdu mu? (bkz. RateLimitingExtensions.PartitionFor)
        var opts = host.Services
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<Api.Infrastructure.RateLimitingOptions>>().Value;
        opts.Backend.Should().Be(Api.Infrastructure.RateLimitBackend.Redis);

        var http = host.CreateClient();

        JsonElement? problem = null;
        RetryConditionHeaderValue? retryAfter = null;

        for (var attempt = 0; attempt < 6 && problem is null; attempt++)
        {
            using var response = await LoginAsync(http, NonExistentUser, "yanlis-sifre");
            if (response.StatusCode != HttpStatusCode.TooManyRequests) continue;

            // Govde TEK KEZ okunur: HttpContent akisi ikinci okumada kapalidir.
            problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            retryAfter = response.Headers.RetryAfter;
        }

        problem.Should().NotBeNull("3 istek hakkı 6 denemede tükenmeliydi (Redis sayacıyla)");

        // Sozlesme InMemory ile BIREBIR ayni: cagiran kod hangi backend'in aktif oldugunu
        // bilmek zorunda degildir (bkz. RateLimitingExtensions.PartitionFor).
        problem!.Value.GetProperty("errorCode").GetString().Should().Be(ExpectedErrorCode);
        problem.Value.GetProperty("errorType").GetString().Should().Be("TooManyRequests");
        retryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task Redis_erisilemezse_istek_fail_open_ile_gecer()
    {
        // Kasitli olarak ERISILEMEZ bir adres (o portta hicbir sey dinlemiyor).
        // AbortOnConnectFail=false sayesinde baglanti nesnesi yine de olusur; ScriptEvaluateAsync
        // patlar, RedisFixedWindowRateLimiter bunu YAKALAYIP siniri UYGULAMADAN gecirir.
        await using var host = WithRedisLimits(authenticationPermits: 1, connectionStringOverride: "127.0.0.1:1");
        var http = host.CreateClient();

        for (var attempt = 0; attempt < 10; attempt++)
        {
            using var response = await LoginAsync(http, NonExistentUser, "yanlis-sifre");
            response.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests,
                "Redis erişilemezken FAIL-OPEN olmalı — sınırlayıcının kendisi çöktüğünde " +
                "banka işlemleri kesilmemeli (bkz. IComplianceGateway ile aynı karar ailesi)");
        }
    }
}
