using System.Net;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// Keyset (cursor) sayfalamanin davranissal kaniti.
/// <para>
/// Sorulan sorular: (1) sayfalar arasinda satir TEKRARLANIYOR ya da ATLANIYOR mu,
/// (2) ekstrenin yuruyen bakiyesi sayfa sinirinda kopuyor mu (sayfalama en kolay burada
/// sessizce bozulur: her sayfa sifirdan toplasaydi ikinci sayfanin bakiyeleri yanlis cikardi),
/// (3) bozuk bir imlec sessizce yanlis sayfa mi doner yoksa hata mi verir?
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class KeysetPaginationTests(BankOpsApiFactory factory)
{
    private static IReadOnlyList<JsonElement> ItemsOf(JsonElement page, string property = "items") =>
        page.GetProperty(property).EnumerateArray().ToList();

    private static string? NextCursorOf(JsonElement page) =>
        page.TryGetProperty("nextCursor", out var cursor) && cursor.ValueKind == JsonValueKind.String
            ? cursor.GetString()
            : null;

    // ----------------------------------------------------------------- denetim izi

    [Fact]
    public async Task Denetim_izi_sayfalari_arasinda_satir_tekrarlanmaz_ve_atlanmaz()
    {
        var auditor = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);

        // Referans: tek seferde alinan genis pencere.
        var reference = ItemsOf(await auditor.GetAsync("/audit/log?take=30"))
            .Select(row => row.GetProperty("id").GetInt64())
            .ToList();

        reference.Should().HaveCount(30, "demo akışı 30'dan fazla denetim kaydı üretir");

        var walked = new List<long>();
        string? cursor = null;

        for (var page = 0; page < 3; page++)
        {
            var query = cursor is null ? "/audit/log?take=10" : $"/audit/log?take=10&cursor={cursor}";
            var response = await auditor.GetAsync(query);

            walked.AddRange(ItemsOf(response).Select(row => row.GetProperty("id").GetInt64()));
            cursor = NextCursorOf(response);
            cursor.Should().NotBeNull("30+ kayıt varken 3 sayfa sonrası hâlâ devam etmelidir");
        }

        walked.Should().Equal(reference, "imleçle yürümek tek seferde okumakla aynı diziyi vermelidir");
        walked.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Denetim_izinde_bozuk_imlec_sessizce_yanlis_sayfa_dondurmez()
    {
        var auditor = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);

        var response = await auditor.Http.GetAsync(
            $"{BankOpsClient.ApiRoot}/audit/log?take=5&cursor=bu-bir-imlec-degil");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("api.cursor.invalid");
    }

    // ----------------------------------------------------------------- ekstre

    /// <summary>
    /// Ekstrenin sayfalanabilmesi icin yeterli hareket uretir. Paylasilan demo hesabi
    /// DEGIL, TAZE acilmis bir hesap kullanilir: demo hesabi onlarca baska testin de
    /// hedefidir ve "tam olarak N satir" gibi kesin bir sayim iddiasi paylasilan, surekli
    /// degisen bir akista guvenilir olmazdi.
    /// </summary>
    private static async Task<Guid> AccountWithMovementsAsync(BankOpsClient teller, int count)
    {
        var accountId = await TransferScenario.OpenFreshAccountAsync(teller);

        for (var i = 0; i < count; i++)
        {
            await teller.PostAsync("/ledger/transactions/deposit", new
            {
                requestId = $"pagination-{Guid.NewGuid()}",
                accountId,
                amount = 10m + i,
                currency = "TRY",
                reference = $"Sayfalama testi {i}"
            });
        }

        return accountId;
    }

    [Fact]
    public async Task Ekstrede_yuruyen_bakiye_sayfa_sinirinda_kopmaz()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        // Taze hesapta sayim MUTLAKTIR: 10 hareket -> tam olarak 10 satir (3+ sayfa icin yeter).
        var accountId = await AccountWithMovementsAsync(teller, count: 10);

        var lines = new List<JsonElement>();
        string? cursor = null;
        decimal? closingBalance = null;

        for (var page = 0; page < 4 && (page == 0 || cursor is not null); page++)
        {
            var path = $"/ledger/accounts/{accountId}/statement?take=3"
                       + (cursor is null ? string.Empty : $"&cursor={cursor}");

            var response = await teller.GetAsync(path);

            closingBalance ??= response.GetProperty("closingBalance").GetDecimal();
            lines.AddRange(ItemsOf(response, "lines"));
            cursor = NextCursorOf(response);
        }

        lines.Should().HaveCountGreaterThanOrEqualTo(9, "3'er satırlık 3+ sayfa gezildi");

        // Ustteki satir kapanis bakiyesini gostermeli: ekstre basligiyla ilk satir ayrilamaz.
        lines[0].GetProperty("runningBalance").GetDecimal().Should().Be(closingBalance!.Value);

        // ASIL KANIT: her satirin bakiyesi, bir ustundekinin etkisi geri alinmis halidir.
        // Her sayfa sifirdan toplasaydi ikinci sayfanin tamami kayardi.
        for (var i = 0; i < lines.Count - 1; i++)
        {
            var current = lines[i];
            var older = lines[i + 1];

            (current.GetProperty("runningBalance").GetDecimal()
             - current.GetProperty("balanceImpact").GetDecimal())
                .Should().Be(older.GetProperty("runningBalance").GetDecimal(),
                    $"{i}. satır ile {i + 1}. satır arasında yürüyen bakiye zinciri kopmuş");
        }

        // Ayni satirlar tek sayfada istendiginde de birebir ayni olmali.
        var single = ItemsOf(
            await teller.GetAsync($"/ledger/accounts/{accountId}/statement?take={lines.Count}"),
            "lines");

        single.Select(l => l.GetProperty("transactionId").GetGuid())
            .Should().Equal(lines.Select(l => l.GetProperty("transactionId").GetGuid()));

        single.Select(l => l.GetProperty("runningBalance").GetDecimal())
            .Should().Equal(lines.Select(l => l.GetProperty("runningBalance").GetDecimal()));
    }

    [Fact]
    public async Task Ekstrede_bozuk_imlec_reddedilir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);

        var response = await teller.Http.GetAsync(
            $"{BankOpsClient.ApiRoot}/ledger/accounts/{accountId}/statement?cursor=xxx");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("api.cursor.invalid");
    }

    // ----------------------------------------------------------------- bildirimler

    [Fact]
    public async Task Gelen_kutusu_imlecle_gezilirken_rozet_sayisi_sayfaya_gore_degismez()
    {
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        // Kutuda en az birkac satir olsun: esik ustu transfer mudure bildirim dusurur.
        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);
        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);

        var reference = ItemsOf(await manager.GetAsync("/notifications?take=6"))
            .Select(row => row.GetProperty("notificationId").GetGuid())
            .ToList();

        reference.Should().HaveCountGreaterThanOrEqualTo(4, "senaryo müdüre birden fazla bildirim düşürür");

        var walked = new List<Guid>();
        var unreadCounts = new List<int>();
        string? cursor = null;

        while (walked.Count < reference.Count)
        {
            var path = "/notifications?take=2" + (cursor is null ? string.Empty : $"&cursor={cursor}");
            var response = await manager.GetAsync(path);

            unreadCounts.Add(response.GetProperty("unreadCount").GetInt32());
            walked.AddRange(ItemsOf(response).Select(row => row.GetProperty("notificationId").GetGuid()));

            cursor = NextCursorOf(response);
            if (cursor is null) break;
        }

        walked.Should().OnlyHaveUniqueItems("aynı bildirim iki sayfada görünmemeli");
        walked.Take(reference.Count).Should().Equal(reference);

        // Rozet bir SAYFA bilgisi degil kutu bilgisidir: sayfa degistikce degismemelidir.
        unreadCounts.Distinct().Should().ContainSingle();
    }

    [Fact]
    public async Task Gelen_kutusunda_bozuk_imlec_reddedilir()
    {
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var response = await manager.Http.GetAsync(
            $"{BankOpsClient.ApiRoot}/notifications?cursor=geçersiz");

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("api.cursor.invalid");
    }
}
