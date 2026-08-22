using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.IntegrationTests;

/// <summary>
/// Istek hizi sinirinin davranissal kaniti.
/// <para>
/// Sorulan sorular: (1) sinir asilinca 429 doner mi ve yanit diger tum hatalarla AYNI
/// sozlesmeyi (<c>ProblemDetails</c> + stabil <c>errorCode</c>) tasir mi, (2) giris ucu ile
/// para hareketi ucu GERCEKTEN ayri kotalar mi kullaniyor, (3) para hareketi kotasi kullanici
/// basina mi (yoksa bir gise gorevlisi tum subeyi kilitler miydi)?
/// </para>
/// <para>
/// <b>Neden ayri bir host?</b> Paylasilan test host'unda sinir kapalidir: onlarca test ayni
/// kullanicilarla yuzlerce istek atar ve acik birakmak testleri birbirine bagimli kilardi.
/// Burada AYNI veritabanina bakan ikinci bir host, bilerek dusuk limitlerle kaldirilir —
/// migration/seed/dispatcher kapali oldugu icin maliyeti yalnizca bir boru hatti kurulumudur.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class RateLimitingTests(BankOpsApiFactory factory)
{
    private const string ExpectedErrorCode = "api.rate_limit.exceeded";

    /// <summary>
    /// Sinir denemeleri VAR OLMAYAN bir kullanici adiyla yapilir.
    /// <para>
    /// Gercek bir demo kullanicisiyla yapilsaydi 5. basarisiz denemede hesap KILITLENIR ve
    /// ayni veritabanini paylasan diger 48 test giris yapamazdi. Hiz siniri zaten uca
    /// ulasmadan devreye girdigi icin kullanicinin var olmasi hiz testi acisindan gereksizdir.
    /// </para>
    /// </summary>
    private const string NonExistentUser = "hiz-siniri-testi-kullanicisi";

    private WebApplicationFactory<Program> WithLimits(
        int authenticationPermits,
        int moneyMovementPermits,
        int globalPermits = 10_000) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                // Sema ve demo verisi paylasilan host tarafindan zaten kuruldu.
                ["BankOps:ApplyMigrationsOnStartup"] = "false",
                ["BankOps:SeedDemoData"] = "false",

                // Ikinci bir dispatcher ayni kuyrugu tuketmesin.
                ["BankOps:Outbox:EnableDispatcher"] = "false",

                ["BankOps:RateLimiting:Enabled"] = "true",
                ["BankOps:RateLimiting:Global:PermitLimit"] = globalPermits.ToString(),
                ["BankOps:RateLimiting:Global:Window"] = "00:01:00",
                ["BankOps:RateLimiting:Authentication:PermitLimit"] = authenticationPermits.ToString(),
                ["BankOps:RateLimiting:Authentication:Window"] = "00:01:00",
                ["BankOps:RateLimiting:MoneyMovement:PermitLimit"] = moneyMovementPermits.ToString(),
                ["BankOps:RateLimiting:MoneyMovement:Window"] = "00:01:00"
            })));

    private static Task<HttpResponseMessage> LoginAsync(HttpClient http, string userName, string password) =>
        http.PostAsJsonAsync($"{BankOpsClient.ApiRoot}/auth/login", new { userName, password });

    private static async Task<HttpClient> SignedInAsync(WebApplicationFactory<Program> host, string userName)
    {
        var http = host.CreateClient();
        using var response = await LoginAsync(http, userName, DemoUsers.Password);
        response.EnsureSuccessStatusCode();

        var login = await response.Content.ReadFromJsonAsync<JsonElement>();

        http.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", login.GetProperty("accessToken").GetString());

        return http;
    }

    private static Task<HttpResponseMessage> DepositAsync(HttpClient http, Guid accountId) =>
        http.PostAsJsonAsync($"{BankOpsClient.ApiRoot}/ledger/transactions/deposit", new
        {
            requestId = $"rate-limit-{Guid.NewGuid()}",
            accountId,
            amount = 1m,
            currency = "TRY",
            reference = "Hiz siniri testi"
        });

    /// <summary>Demo hesaplarindan birinin kimligi — paylasilan host uzerinden okunur.</summary>
    private async Task<Guid> DemoAccountAsync()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);
        return accountId;
    }

    [Fact]
    public async Task Giris_ucu_sinir_asilinca_429_ve_ayni_hata_sozlesmesini_doner()
    {
        await using var host = WithLimits(authenticationPermits: 3, moneyMovementPermits: 100);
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

        problem.Should().NotBeNull("3 istek hakki 6 denemede tukenmeliydi");

        // Sozlesme: 429 de diger tum hatalar gibi ProblemDetails + stabil errorCode tasir.
        problem!.Value.GetProperty("errorCode").GetString().Should().Be(ExpectedErrorCode);
        problem.Value.GetProperty("errorType").GetString().Should().Be("TooManyRequests");
        problem.Value.GetProperty("correlationId").GetString().Should().NotBeNullOrWhiteSpace();
        problem.Value.GetProperty("status").GetInt32().Should().Be(429);

        // Retry-After olmadan istemci ne kadar bekleyecegini bilemez ve siki bir donguye girer.
        retryAfter.Should().NotBeNull();
    }

    [Fact]
    public async Task Giris_kotasi_tukense_bile_para_hareketi_kotasi_ayaktadir()
    {
        var accountId = await DemoAccountAsync();

        await using var host = WithLimits(authenticationPermits: 3, moneyMovementPermits: 100);

        // Once oturum ac (kota harcanmadan), sonra giris kotasini bilerek tuket.
        var teller = await SignedInAsync(host, DemoUsers.TellerKadikoy);

        var anonymous = host.CreateClient();
        for (var attempt = 0; attempt < 6; attempt++)
        {
            using var _ = await LoginAsync(anonymous, NonExistentUser, "yanlis-sifre");
        }

        using var blockedLogin = await LoginAsync(anonymous, DemoUsers.TellerKadikoy, DemoUsers.Password);
        blockedLogin.StatusCode.Should().Be(HttpStatusCode.TooManyRequests);

        // Iki uc AYNI sayaci paylassaydi bu istek de reddedilirdi. Gerekce: giris ucundaki
        // tehdit (kaba kuvvet + PBKDF2 maliyeti) ile para hareketindeki tehdit (hatali
        // istemci dongusu) ayni sayiyla korunamaz.
        using var deposit = await DepositAsync(teller, accountId);
        deposit.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Para_hareketi_kotasi_kullanici_basinadir_baska_operator_etkilenmez()
    {
        var accountId = await DemoAccountAsync();

        await using var host = WithLimits(authenticationPermits: 50, moneyMovementPermits: 3);

        var teller = await SignedInAsync(host, DemoUsers.TellerKadikoy);
        var manager = await SignedInAsync(host, DemoUsers.ManagerKadikoy);

        HttpStatusCode? tellerBlocked = null;

        for (var attempt = 0; attempt < 6 && tellerBlocked is null; attempt++)
        {
            using var response = await DepositAsync(teller, accountId);
            if (response.StatusCode == HttpStatusCode.TooManyRequests) tellerBlocked = response.StatusCode;
        }

        tellerBlocked.Should().Be(HttpStatusCode.TooManyRequests, "3 istek hakki 6 denemede tukenmeliydi");

        // Kota IP basina olsaydi ayni ag cikisini paylasan mudur de kilitlenirdi —
        // bir gise gorevlisinin hatasi tum subeyi durdururdu.
        using var managerDeposit = await DepositAsync(manager, accountId);
        managerDeposit.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Sinir_kapatilabilir_ve_kapaliyken_hicbir_istek_reddedilmez()
    {
        // Paylasilan host'ta sinir kapali: 48 entegrasyon testinin birbirinin kotasini
        // yemeden kosabilmesi bu ayara baglidir; kapali oldugunun kaniti burada.
        var options = factory.Services
            .GetRequiredService<Microsoft.Extensions.Options.IOptions<Api.Infrastructure.RateLimitingOptions>>();

        options.Value.Enabled.Should().BeFalse();

        var http = factory.CreateClient();

        for (var attempt = 0; attempt < 20; attempt++)
        {
            using var response = await LoginAsync(http, NonExistentUser, "yanlis-sifre");
            response.StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        }
    }
}
