using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using BankOps.Shared.Infrastructure.Serialization;

namespace BankOps.IntegrationTests.Infrastructure;

/// <summary>Demo kullanicilari — sifreleri seed'de ayni.</summary>
public static class DemoUsers
{
    public const string Password = "BankOps!2025";

    public const string Admin = "admin";
    public const string TellerKadikoy = "gise.kadikoy";
    public const string TellerBesiktas = "gise.besiktas";
    public const string LoanOfficerKadikoy = "kredi.kadikoy";
    public const string ManagerKadikoy = "mudur.kadikoy";
    public const string ComplianceOfficer = "uyum";
    public const string SeniorComplianceOfficer = "uyum.kidemli";
    public const string BackOffice = "operasyon";
}

/// <summary>
/// Testlerin API'ye JWT ile konustugu ince istemci. Gercek HTTP boru hattindan gecer:
/// authorization policy'leri, model binding, hata haritalamasi ve audit filtresi dahil.
/// </summary>
public sealed class BankOpsClient(HttpClient http)
{
    public const string ApiRoot = "/api/v1";

    public HttpClient Http => http;

    public static async Task<BankOpsClient> SignInAsync(BankOpsApiFactory factory, string userName)
    {
        var http = factory.CreateClient();

        var response = await http.PostAsJsonAsync(
            $"{ApiRoot}/auth/login",
            new { userName, password = DemoUsers.Password });

        response.EnsureSuccessStatusCode();

        var login = await response.Content.ReadFromJsonAsync<JsonElement>();
        var token = login.GetProperty("accessToken").GetString();

        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new BankOpsClient(http);
    }

    public async Task<JsonElement> GetAsync(string path)
    {
        var response = await http.GetAsync(ApiRoot + path);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>
    /// Keyset sayfalanmis bir uctan yalnizca <c>items</c> dizisini okur.
    /// <para>
    /// Sayfalanan uclar (denetim izi, gelen kutusu, dead letter) duz dizi degil imlec tasiyan
    /// bir zarf doner; testlerin her cagriida bunu acmasi gurultu olurdu.
    /// </para>
    /// </summary>
    public async Task<JsonElement> GetItemsAsync(string path) =>
        (await GetAsync(path)).GetProperty("items");

    public Task<HttpResponseMessage> PostRawAsync(string path, object? body = null) =>
        http.PostAsJsonAsync(ApiRoot + path, body ?? new { }, BankOpsJson.Options);

    public async Task<JsonElement> PostAsync(string path, object? body = null)
    {
        var response = await PostRawAsync(path, body);

        if (!response.IsSuccessStatusCode)
        {
            var problem = await response.Content.ReadAsStringAsync();
            throw new HttpRequestException($"POST {path} -> {(int)response.StatusCode}: {problem}");
        }

        return response.StatusCode == System.Net.HttpStatusCode.NoContent
            ? default
            : await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    /// <summary>Hata yanitindaki stabil <c>errorCode</c>'u okur — testler mesaja degil KODA bakar.</summary>
    public static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        return problem.TryGetProperty("errorCode", out var code) ? code.GetString() : null;
    }
}
