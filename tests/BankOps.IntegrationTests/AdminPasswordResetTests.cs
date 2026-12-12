using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// Admin tarafindan sifre sifirlama: geçici sifre + ilk giriste zorunlu degisim.
/// <para>
/// Sorulan sorular: (1) geçici sifre gercekten calisiyor mu, (2) eski sifre artik
/// calismiyor mu, (3) <c>mustChangePassword</c> dogru anda true/false oluyor mu,
/// (4) sifirlama acik oturumlari dusuruyor mu, (5) pasif/var olmayan kullanici icin
/// dogru hata donuyor mu, (6) islem denetim izine <c>Identity.PasswordReset</c> olarak
/// dusuyor mu.
/// </para>
/// <para>
/// Her test KENDI kullanicisini olusturur — paylasilan demo hesaplarinin sifresini
/// sifirlamak ayni veritabanini kullanan diger testleri kirardi.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class AdminPasswordResetTests(BankOpsApiFactory factory)
{
    private const string InitialPassword = "GeciciSifre!2026";

    private sealed record TestUser(Guid UserId, string UserName);

    private sealed record Session(HttpClient Http, string AccessToken, string RefreshToken);

    private async Task<TestUser> CreateUserAsync(string label)
    {
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        var branches = await admin.GetAsync("/identity/branches");
        var branchId = branches.EnumerateArray().First().GetProperty("branchId").GetGuid();

        var userName = $"test.{label}.{Guid.NewGuid():N}"[..24];

        var created = await admin.PostAsync("/identity/users", new
        {
            userName,
            email = $"{userName}@bankops.test",
            fullName = "Test Kullanıcısı",
            password = InitialPassword,
            role = "Teller",
            branchId
        });

        return new TestUser(created.GetProperty("userId").GetGuid(), userName);
    }

    private async Task<Session> SignInAsync(string userName, string password)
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
    public async Task Sifirlama_gecici_sifreyi_dondurur_ve_eski_sifre_artik_calismaz()
    {
        var user = await CreateUserAsync("reset-basic");
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        var result = await admin.PostAsync($"/identity/users/{user.UserId}/reset-password");
        var temporaryPassword = result.GetProperty("temporaryPassword").GetString();

        temporaryPassword.Should().NotBeNullOrWhiteSpace();

        using var oldPasswordLogin = await factory.CreateClient().PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/login", new { userName = user.UserName, password = InitialPassword });
        oldPasswordLogin.StatusCode.Should().Be(HttpStatusCode.Forbidden, "eski şifre artık geçerli olmamalı");

        using var newPasswordLogin = await factory.CreateClient().PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/login", new { userName = user.UserName, password = temporaryPassword });
        newPasswordLogin.StatusCode.Should().Be(HttpStatusCode.OK, "geçici şifre gerçekten çalışmalı");
    }

    [Fact]
    public async Task Sifirlama_sonrasi_giris_yaniti_zorunlu_degisimi_isaretler()
    {
        var user = await CreateUserAsync("reset-flag");
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        var result = await admin.PostAsync($"/identity/users/{user.UserId}/reset-password");
        var temporaryPassword = result.GetProperty("temporaryPassword").GetString()!;

        var session = await SignInAsync(user.UserName, temporaryPassword);

        using var loginResponse = await factory.CreateClient().PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/login", new { userName = user.UserName, password = temporaryPassword });
        var login = await loginResponse.Content.ReadFromJsonAsync<JsonElement>();
        login.GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();

        using var profile = await session.Http.GetAsync($"{BankOpsClient.ApiRoot}/auth/me");
        var body = await profile.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("mustChangePassword").GetBoolean().Should()
            .BeTrue("sayfa yenilendiğinde de zorunlu değişimin sürdüğü bilinmeli");
    }

    [Fact]
    public async Task Kendi_secimiyle_sifre_degistirince_zorunlu_isaret_kalkar()
    {
        var user = await CreateUserAsync("reset-clears");
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        var result = await admin.PostAsync($"/identity/users/{user.UserId}/reset-password");
        var temporaryPassword = result.GetProperty("temporaryPassword").GetString()!;

        var session = await SignInAsync(user.UserName, temporaryPassword);

        const string chosenPassword = "KullaniciSectiSifre!2026";
        using var changeResponse = await session.Http.PostAsJsonAsync(
            $"{BankOpsClient.ApiRoot}/auth/change-password",
            new { currentPassword = temporaryPassword, newPassword = chosenPassword });
        changeResponse.StatusCode.Should().Be(HttpStatusCode.OK);

        // Sifre degisimi TUM biletleri dusurur (kendisi dahil); yeniden giris gerekir.
        var newSession = await SignInAsync(user.UserName, chosenPassword);

        using var profile = await newSession.Http.GetAsync($"{BankOpsClient.ApiRoot}/auth/me");
        var body = await profile.Content.ReadFromJsonAsync<JsonElement>();
        body.GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();
    }

    [Fact]
    public async Task Sifirlama_acik_oturumlari_dusurur()
    {
        var user = await CreateUserAsync("reset-revokes");
        var session = await SignInAsync(user.UserName, InitialPassword);

        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);
        var result = await admin.PostAsync($"/identity/users/{user.UserId}/reset-password");
        result.GetProperty("revokedSessionCount").GetInt32().Should().BeGreaterThanOrEqualTo(1);

        using var refreshed = await RefreshAsync(session.RefreshToken);
        refreshed.StatusCode.Should().Be(HttpStatusCode.Forbidden, "sıfırlama öncesi açık bilet düşürülmüş olmalı");
    }

    [Fact]
    public async Task Pasif_kullanicinin_sifresi_sifirlanamaz()
    {
        var user = await CreateUserAsync("reset-inactive");
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        await admin.PostAsync($"/identity/users/{user.UserId}/deactivate");

        using var response = await admin.PostRawAsync($"/identity/users/{user.UserId}/reset-password");
        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("identity.user.inactive");
    }

    [Fact]
    public async Task Var_olmayan_kullanici_icin_404_doner()
    {
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        using var response = await admin.PostRawAsync($"/identity/users/{Guid.NewGuid()}/reset-password");
        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("identity.user.not_found");
    }

    [Fact]
    public async Task Admin_disindaki_rol_sifirlayamaz()
    {
        var user = await CreateUserAsync("reset-forbidden");
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        using var response = await teller.PostRawAsync($"/identity/users/{user.UserId}/reset-password");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Sifirlama_denetim_izine_Identity_PasswordReset_olarak_duser()
    {
        var user = await CreateUserAsync("reset-audit");
        var admin = await BankOpsClient.SignInAsync(factory, DemoUsers.Admin);

        await admin.PostAsync($"/identity/users/{user.UserId}/reset-password");

        // EntityId burada olayin KENDI kimligidir (DomainEventAuditHandler jenerik davranir);
        // hedef kullanici ancak serilestirilmis govdede (dataJson) gorunur.
        await Eventually.TrueAsync(
            async () =>
            {
                var log = await admin.GetItemsAsync("/audit/log?module=Identity&eventType=Identity.PasswordReset");
                return log.EnumerateArray()
                    .Any(entry => (entry.GetProperty("dataJson").GetString() ?? string.Empty)
                        .Contains(user.UserId.ToString(), StringComparison.OrdinalIgnoreCase));
            },
            "sıfırlama Identity.PasswordReset olarak denetim izine düşmedi");
    }
}
