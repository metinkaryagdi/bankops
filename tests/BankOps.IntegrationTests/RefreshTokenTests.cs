using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// Refresh token akisinin davranissal kaniti.
/// <para>
/// Sorulan sorular: (1) bilet gercekten YENI bir access token uretiyor mu, (2) rotasyon
/// calisiyor mu — eski bilet ikinci kez kullanilabiliyor mu, (3) iptal edilmis bir bilet
/// sunuldugunda yalnizca o istek mi reddediliyor yoksa <b>tum zincir</b> mi dusuruluyor,
/// (4) sifre degisimi acik oturumlari kapatiyor mu?
/// </para>
/// <para>
/// Her test KENDI kullanicisini olusturur (Admin ucundan). Paylasilan demo kullanicilarinin
/// biletlerini iptal etmek ya da sifrelerini degistirmek, ayni veritabanini kullanan diger
/// 58 testi kirardi.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class RefreshTokenTests(BankOpsApiFactory factory)
{
    private const string InitialPassword = "GeciciSifre!2026";

    private sealed record Session(HttpClient Http, string AccessToken, string RefreshToken);

    /// <summary>Testin kendi kullanicisi — paylasilan demo hesaplarina dokunulmaz.</summary>
    private async Task<string> CreateUserAsync(string label)
    {
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        var branches = await admin.GetAsync("/identity/branches");
        var branchId = branches.EnumerateArray().First().GetProperty("branchId").GetGuid();

        var userName = $"test.{label}.{Guid.NewGuid():N}"[..24];

        await admin.PostAsync("/identity/users", new
        {
            userName,
            email = $"{userName}@bankops.test",
            fullName = "Test Kullanıcısı",
            password = InitialPassword,
            role = "Teller",
            branchId
        });

        return userName;
    }

    private async Task<Session> SignInAsync(string userName, string password = InitialPassword)
    {
        var http = factory.CreateClient();

        using var response = await http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/login", new { userName, password });

        response.EnsureSuccessStatusCode();

        var login = await response.Content.ReadFromJsonAsync<JsonElement>();

        var accessToken = login.GetProperty("accessToken").GetString()!;
        var refreshToken = login.GetProperty("refreshToken").GetString()!;

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        return new Session(http, accessToken, refreshToken);
    }

    private Task<HttpResponseMessage> RefreshAsync(string refreshToken) =>
        factory.CreateClient().PostAsJsonAsync($"{BankOpsClient.ApiRoot}/auth/refresh", new { refreshToken });

    [Fact]
    public async Task Giris_hem_access_hem_refresh_token_doner()
    {
        var userName = await CreateUserAsync("login");
        var session = await SignInAsync(userName);

        session.AccessToken.Should().NotBeNullOrWhiteSpace();
        session.RefreshToken.Should().NotBeNullOrWhiteSpace();

        // Refresh token access token DEGILDIR: JWT gibi noktalarla ayrilmis uc parcasi yoktur.
        session.RefreshToken.Should().NotContain(".");
    }

    [Fact]
    public async Task Bilet_yeni_bir_access_token_uretir_ve_KENDISI_de_yenilenir()
    {
        var userName = await CreateUserAsync("rotate");
        var session = await SignInAsync(userName);

        using var response = await RefreshAsync(session.RefreshToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var refreshed = await response.Content.ReadFromJsonAsync<JsonElement>();

        var newRefreshToken = refreshed.GetProperty("refreshToken").GetString()!;
        newRefreshToken.Should().NotBe(session.RefreshToken, "her yenileme YENI bir bilet üretir (rotasyon)");

        refreshed.GetProperty("userName").GetString().Should().Be(userName);
        refreshed.GetProperty("accessToken").GetString().Should().NotBeNullOrWhiteSpace();

        // Yeni access token gercekten calismali.
        var http = factory.CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", refreshed.GetProperty("accessToken").GetString());

        using var profile = await http.GetAsync($"{BankOpsClient.ApiRoot}/auth/me");
        profile.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    /// <summary>
    /// Rotasyonun bedeli ve kazanci ayni yerde: calinan bir bilet EN FAZLA bir kez
    /// kullanilabilir. Ikinci kullanim, mesru kullanici zaten yenilemis oldugu icin
    /// gorunur hale gelir.
    /// </summary>
    [Fact]
    public async Task Kullanilmis_bilet_ikinci_kez_kabul_edilmez_ve_TUM_zincir_dusurulur()
    {
        var userName = await CreateUserAsync("reuse");
        var session = await SignInAsync(userName);

        // 1. yenileme: basarili, yeni bilet alinir.
        string secondToken;
        using (var first = await RefreshAsync(session.RefreshToken))
        {
            first.StatusCode.Should().Be(HttpStatusCode.OK);
            secondToken = (await first.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("refreshToken").GetString()!;
        }

        // 2. ESKI bileti tekrar sun: bu bir tekrar saldirisi imzasidir.
        using (var replay = await RefreshAsync(session.RefreshToken))
        {
            replay.StatusCode.Should().Be(HttpStatusCode.Forbidden);

            // Hangi biletin neden gecersiz oldugu SOYLENMEZ: saldirgana bilgi vermez.
            (await BankOpsClient.ReadErrorCodeAsync(replay))
                .Should().Be("identity.refresh_token.invalid");
        }

        // 3. ASIL KANIT: mesru kullanicinin YENI bileti de artik gecersizdir. Hangi tarafin
        //    saldirgan oldugu bilinemez, bu yuzden ikisi de yeniden giris yapmaya zorlanir.
        using var afterReuse = await RefreshAsync(secondToken);
        afterReuse.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Cikis_bileti_dusurur_access_token_ise_suresi_dolana_kadar_yasar()
    {
        var userName = await CreateUserAsync("logout");
        var session = await SignInAsync(userName);

        using var logout = await session.Http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/logout", new { refreshToken = session.RefreshToken });

        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);

        using var refreshed = await RefreshAsync(session.RefreshToken);
        refreshed.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // BILINCLI SINIR: access token iptal edilemez, cikistan sonra da suresi dolana
        // kadar gecerlidir. "Aninda cikis" her istekte veritabanina bakan bir kara liste
        // isterdi ve JWT'nin durumsuz dogrulama kazancini geri verirdi.
        using var stillValid = await session.Http.GetAsync($"{BankOpsClient.ApiRoot}/auth/me");
        stillValid.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Bilet_gonderilmeyen_cikis_da_basarili_doner()
    {
        var userName = await CreateUserAsync("logout-empty");
        var session = await SignInAsync(userName);

        using var logout = await session.Http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/logout", new { refreshToken = (string?)null });

        // "Cikamadim" diye ekranda kalan bir kullanici, cikmis bir kullanicidan kotudur.
        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task Baskasinin_bileti_cikis_ile_dusurulemez()
    {
        var victimName = await CreateUserAsync("victim");
        var attackerName = await CreateUserAsync("attacker");

        var victim = await SignInAsync(victimName);
        var attacker = await SignInAsync(attackerName);

        using var logout = await attacker.Http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/logout", new { refreshToken = victim.RefreshToken });

        logout.StatusCode.Should().Be(HttpStatusCode.NoContent);

        // Kurbanin oturumu AYAKTA olmali: baskasinin biletini dusurmek cikis degil,
        // hizmet engellemedir.
        using var stillWorks = await RefreshAsync(victim.RefreshToken);
        stillWorks.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ------------------------------------------------------------------ sifre degistirme

    [Fact]
    public async Task Sifre_degisimi_TUM_acik_oturumlari_dusurur()
    {
        var userName = await CreateUserAsync("password");

        // Ayni kullanici iki cihazdan giris yapmis olsun.
        var deviceA = await SignInAsync(userName);
        var deviceB = await SignInAsync(userName);

        const string newPassword = "YeniSifre!2026x";

        var response = await deviceA.Http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/change-password",
            new { currentPassword = InitialPassword, newPassword });

        response.StatusCode.Should().Be(HttpStatusCode.OK);

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("revokedSessionCount").GetInt32()
            .Should().BeGreaterThanOrEqualTo(2, "iki cihazın bileti de düşürülmeliydi");

        response.Dispose();

        // Sifre degistirmenin en yaygin sebebi "birisi erisiyor olabilir" endisesidir;
        // acik biletleri birakmak islemi anlamsiz kilardi.
        using (var otherDevice = await RefreshAsync(deviceB.RefreshToken))
        {
            otherDevice.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }

        using (var ownDevice = await RefreshAsync(deviceA.RefreshToken))
        {
            ownDevice.StatusCode.Should().Be(HttpStatusCode.Forbidden, "kendi bileti de düşürülür");
        }

        // Yeni sifre calisir, eskisi calismaz.
        var reSignedIn = await SignInAsync(userName, newPassword);
        reSignedIn.RefreshToken.Should().NotBeNullOrWhiteSpace();

        using var oldPassword = await factory.CreateClient().PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/login", new { userName, password = InitialPassword });

        oldPassword.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Mevcut_sifre_yanlissa_degisiklik_reddedilir()
    {
        var userName = await CreateUserAsync("wrong-current");
        var session = await SignInAsync(userName);

        using var response = await session.Http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/change-password",
            new { currentPassword = "bu-sifre-yanlis", newPassword = "YeniSifre!2026x" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("identity.password.current_mismatch");

        // Oturum ETKILENMEZ: basarisiz bir deneme acik biletleri dusurmemelidir.
        using var stillActive = await RefreshAsync(session.RefreshToken);
        stillActive.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Kisa_yeni_sifre_reddedilir()
    {
        var userName = await CreateUserAsync("short");
        var session = await SignInAsync(userName);

        using var response = await session.Http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/change-password",
            new { currentPassword = InitialPassword, newPassword = "kısa" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Oturum_acmamis_kullanici_sifre_degistiremez()
    {
        using var response = await factory.CreateClient().PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/change-password",
            new { currentPassword = InitialPassword, newPassword = "YeniSifre!2026x" });

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Uydurma_bilet_kabul_edilmez()
    {
        using var response = await RefreshAsync("bu-bir-bilet-degil");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("identity.refresh_token.invalid");
    }

    [Fact]
    public async Task Pasife_alinan_kullanicinin_bileti_calismaz()
    {
        var userName = await CreateUserAsync("deactivated");
        var session = await SignInAsync(userName);

        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);
        var users = await admin.GetAsync("/identity/users");

        var userId = users.EnumerateArray()
            .First(u => u.GetProperty("userName").GetString() == userName)
            .GetProperty("userId").GetGuid();

        await admin.PostAsync($"/identity/users/{userId}/deactivate");

        // Access token'in kisa olmasinin butun amaci: bu karar en gec omru kadar sonra
        // etkili olsun. Yenileme yolu ise ANINDA kapanir.
        using var response = await RefreshAsync(session.RefreshToken);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
