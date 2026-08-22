using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Testcontainers.Redis;

namespace BankOps.IntegrationTests;

/// <summary>
/// <see cref="RedisRateLimitingTests"/> TEK bir API host'unun gercek bir Redis'e dogru
/// komutlar urettigini kanitlar ama bilincli olarak KAPSAM DISI birakti: coklu UYGULAMA
/// ORNEGININ ayni sayaci GERCEKTEN paylastigini. Bu sinif tam olarak o bosluk icindir —
/// AYNI Redis container'ina bagli IKI AYRI <c>WebApplicationFactory&lt;Program&gt;</c>
/// host'u (iki bagimsiz "sure├g" simulasyonu) kurar ve birinin harcadigi payin digeri
/// tarafindan GORULDUGUNU dogrudan gozlemler.
/// <para>
/// <b>KARAR NOTU — neden IP bazli <c>auth:{ip}</c> degil, kullanici bazli
/// <c>global:user:{id}</c> bolumu?</b> Gorev tanimi IP bazli giris ucunu (<c>Authentication</c>
/// politikasi) onerdi, ama <c>TestServer</c>'in simule ettigi istemci adresi
/// <c>HttpContext.Connection.RemoteIpAddress</c> icin dokumante edilmis bir garanti tasimaz —
/// iki BAGIMSIZ <c>WebApplicationFactory</c> ornegi arasinda ayni sabit degeri urettigini
/// varsaymak testin ASIL iddiasini (iki gercek sureç ayni sayaci paylasiyor) TestServer'in
/// bir uygulama detayina baglar. Kullanici kimligi ise JWT'nin icinden gelir — HER IKI host
/// da AYNI paylasilan Postgres'e (ayni demo kullanicisi, ayni <c>userId</c>) karsi dogruladigi
/// icin bolum anahtari (<c>IdentityKeyOf</c> → <c>user:{id}</c>) iki host arasinda GARANTI
/// olarak ayni cikar. Sinir kaynagi olarak <c>MoneyMovement</c> yerine <c>Global</c> secildi:
/// <c>GET /ledger/accounts</c>'ta ozel bir <c>[EnableRateLimiting]</c> policy'si yoktur, yani
/// gozlemlenen 429 SADECE Global sayacindan gelir — baska bir politikayla karisma riski yoktur.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class RedisMultiInstanceRateLimitingTests(BankOpsApiFactory factory) : IAsyncLifetime
{
    private readonly RedisContainer _redis = new RedisBuilder().WithImage("redis:7-alpine").Build();

    public Task InitializeAsync() => _redis.StartAsync();

    public Task DisposeAsync() => _redis.DisposeAsync().AsTask();

    private WebApplicationFactory<Program> NewHost(int globalPermitLimit) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Sema ve demo verisi paylasilan host tarafindan zaten kuruldu (bkz. RedisRateLimitingTests).
                ["BankOps:ApplyMigrationsOnStartup"] = "false",
                ["BankOps:SeedDemoData"] = "false",
                ["BankOps:Outbox:EnableDispatcher"] = "false",

                ["BankOps:RateLimiting:Enabled"] = "true",
                ["BankOps:RateLimiting:Backend"] = "Redis",
                ["BankOps:RateLimiting:Redis:ConnectionString"] = _redis.GetConnectionString(),
                ["BankOps:RateLimiting:Global:PermitLimit"] = globalPermitLimit.ToString(),
                ["BankOps:RateLimiting:Global:Window"] = "00:01:00",

                // Diger iki politika bilerek COK YUKSEK: gozlemlenen 429'un tek kaynagi
                // Global sayaci olsun, giris ya da para hareketi sinirlarina karismasin.
                ["BankOps:RateLimiting:Authentication:PermitLimit"] = "10000",
                ["BankOps:RateLimiting:Authentication:Window"] = "00:01:00",
                ["BankOps:RateLimiting:MoneyMovement:PermitLimit"] = "10000",
                ["BankOps:RateLimiting:MoneyMovement:Window"] = "00:01:00"
            })));

    private static async Task<HttpClient> SignedInClientAsync(WebApplicationFactory<Program> host, string userName)
    {
        var http = host.CreateClient();

        var response = await http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/login", new { userName, password = DemoUsers.Password });
        response.EnsureSuccessStatusCode();

        var login = await response.Content.ReadFromJsonAsync<JsonElement>();
        http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", login.GetProperty("accessToken").GetString());

        return http;
    }

    /// <summary>
    /// ASIL KANIT. Ayni kullanici olarak IKI AYRI host'tan giris yapilir (ikisi de ayni
    /// paylasilan veritabanina karsi dogrular, ayni <c>userId</c>'yi uretir). Host A limitin
    /// (3) bir kismini tuketir; host B'nin GORDUGU sayac host A'nin harcamasini icermelidir —
    /// aksi halde iki "surec" birbirinden BAGIMSIZ sayaç tutuyor demektir ve dagitiklik
    /// iddiasi cokerdi.
    /// </summary>
    [Fact]
    public async Task Iki_ayri_host_ayni_kullanicinin_global_sayacini_gercekten_paylasir()
    {
        const int globalPermitLimit = 3;

        await using var hostA = NewHost(globalPermitLimit);
        await using var hostB = NewHost(globalPermitLimit);

        var clientA = await SignedInClientAsync(hostA, DemoUsers.TellerKadikoy);
        var clientB = await SignedInClientAsync(hostB, DemoUsers.TellerKadikoy);

        // Host A: 2 istek. Limit (3) HENUZ dolmadi — sayac simdi 2.
        for (var i = 0; i < 2; i++)
        {
            using var response = await clientA.GetAsync($"{BankOpsClient.ApiRoot}/ledger/accounts");
            response.StatusCode.Should().Be(HttpStatusCode.OK, "host A'nin ilk iki istegi limitin altinda kalmali");
        }

        // Host B, AYNI kullanici: 1. istek toplami 3'e tasir (hala izinli, TAM sinirda).
        using (var thirdRequest = await clientB.GetAsync($"{BankOpsClient.ApiRoot}/ledger/accounts"))
        {
            thirdRequest.StatusCode.Should().Be(HttpStatusCode.OK,
                "toplam 3. istek (host A: 2 + host B: 1) hala izin verilen sinirin ICINDE");
        }

        // Host B, 2. istegi: toplam sayac 4'e tasar — SADECE host A'nin harcadigi pay
        // GORULUYORSA bu istek reddedilir. Bagimsiz sayaclarda host B kendi basina henuz
        // 2. istegindedir ve serbest kalirdi.
        using var fourthRequest = await clientB.GetAsync($"{BankOpsClient.ApiRoot}/ledger/accounts");

        fourthRequest.StatusCode.Should().Be(HttpStatusCode.TooManyRequests,
            "host B'nin sayaci host A'dan bagimsiz olsaydi bu 4. istek (host B'nin kendi 2.si) serbest kalirdi — " +
            "429 ancak IKI host AYNI Redis sayacini PAYLASIYORSA gelir");

        var problem = await fourthRequest.Content.ReadFromJsonAsync<JsonElement>();
        problem.GetProperty("errorCode").GetString().Should().Be("api.rate_limit.exceeded");
    }
}
