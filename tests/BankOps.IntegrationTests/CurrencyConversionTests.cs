using System.Net;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Contracts.Seeding;

namespace BankOps.IntegrationTests;

/// <summary>
/// Cok para birimli + FX cevrimi. Defterde IKI AYRI (her biri kendi icinde dengeli) yevmiye
/// kaydi olusturulur — <c>JournalEntry.Create</c>'in tek para birimi kurali GEVSETILMEZ.
/// <para>
/// Sorulan sorular: (1) cevrim dogru kurla dogru tutari uretiyor mu, (2) kur farki (komisyon)
/// dogru hesaba dusuyor mu, (3) ASIL KANIT — gun sonu mutabakati cevrim sonrasi HALA dengeli
/// mi (iki ayri para biriminde iki ayri kayit varken), (4) idempotency korunuyor mu,
/// (5) desteklenmeyen yon (TRY -&gt; yabanci) reddediliyor mu.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class CurrencyConversionTests(BankOpsApiFactory factory)
{
    private const string Reference = "Test doviz cevrimi";

    [Fact]
    public async Task Fx_rate_tablosu_musteri_kurunu_referans_kurdan_ayrica_gosterir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        var rates = await teller.GetAsync("/ledger/fx-rates");
        var usd = rates.EnumerateArray().Single(r => r.GetProperty("foreignCurrency").GetString() == "USD");

        usd.GetProperty("midRate").GetDecimal().Should().Be(34.50m);
        usd.GetProperty("spreadPercent").GetDecimal().Should().Be(0.5m);
        usd.GetProperty("customerRate").GetDecimal().Should().Be(34.3275m, "34,50 * (1 - 0,5/100)");
    }

    [Fact]
    public async Task Doviz_cevrimi_iki_hesabi_da_dogru_tutarla_gunceller()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (usdAccountId, tryAccountId) = await AccountsAsync(teller);

        var usdBefore = await TransferScenario.BalanceAsync(teller, usdAccountId);
        var tryBefore = await TransferScenario.BalanceAsync(teller, tryAccountId);

        var response = await teller.PostAsync("/ledger/transactions/convert", new
        {
            requestId = $"fx-convert-{Guid.NewGuid()}",
            sourceAccountId = usdAccountId,
            targetAccountId = tryAccountId,
            amount = 100m,
            reference = Reference
        });

        response.GetProperty("appliedRate").GetDecimal().Should().Be(34.3275m);
        response.GetProperty("convertedAmount").GetDecimal().Should().Be(3_432.75m);
        response.GetProperty("spreadIncome").GetDecimal().Should().Be(17.25m, "3.450,00 - 3.432,75");
        response.GetProperty("wasIdempotentReplay").GetBoolean().Should().BeFalse();

        (await TransferScenario.BalanceAsync(teller, usdAccountId)).Should().Be(usdBefore - 100m);
        (await TransferScenario.BalanceAsync(teller, tryAccountId)).Should().Be(tryBefore + 3_432.75m);
    }

    [Fact]
    public async Task Ayni_requestId_ile_tekrar_gonderim_yeni_kayit_uretmez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (usdAccountId, tryAccountId) = await AccountsAsync(teller);
        var requestId = $"fx-idempotent-{Guid.NewGuid()}";

        var body = new
        {
            requestId, sourceAccountId = usdAccountId, targetAccountId = tryAccountId,
            amount = 50m, reference = Reference
        };

        await teller.PostAsync("/ledger/transactions/convert", body);
        var usdAfterFirst = await TransferScenario.BalanceAsync(teller, usdAccountId);

        var replay = await teller.PostAsync("/ledger/transactions/convert", body);
        replay.GetProperty("wasIdempotentReplay").GetBoolean().Should().BeTrue();

        (await TransferScenario.BalanceAsync(teller, usdAccountId)).Should().Be(
            usdAfterFirst, "tekrar gonderim ikinci kez para cekmemeli");
    }

    /// <summary>ASIL KANIT: iki ayri para biriminde iki ayri yevmiye kaydi varken gun sonu mutabakati hala dengeli.</summary>
    [Fact]
    public async Task Cevrim_sonrasi_gun_sonu_mutabakati_hala_dengelidir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (usdAccountId, tryAccountId) = await AccountsAsync(teller);

        await teller.PostAsync("/ledger/transactions/convert", new
        {
            requestId = $"fx-reconciliation-{Guid.NewGuid()}",
            sourceAccountId = usdAccountId,
            targetAccountId = tryAccountId,
            amount = 75m,
            reference = Reference
        });

        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);
        var endOfDay = await backOffice.PostAsync("/operations/end-of-day/run", new { });

        endOfDay.GetProperty("summary").GetProperty("isBalanced").GetBoolean().Should().BeTrue(
            "cevrimin ikinci (TRY) bacagindaki komisyon bacagi dahil, her yevmiye kaydi KENDI icinde dengeli olmalidir");
    }

    /// <summary>
    /// Ters yon: TRY -&gt; yabanci para. Komisyon burada da HER ZAMANKI GIBI TRY'de kalir,
    /// ama artik KAYNAK bacakta kesilir (musteri TAM TRY tutariyla borclanir, kasa NET
    /// tutarla alacaklanir) — bkz. ConvertCurrencyCommand KARAR NOTU.
    /// </summary>
    [Fact]
    public async Task TRY_dan_yabanci_paraya_cevrim_iki_hesabi_da_dogru_tutarla_gunceller()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (usdAccountId, tryAccountId) = await AccountsAsync(teller);

        var usdBefore = await TransferScenario.BalanceAsync(teller, usdAccountId);
        var tryBefore = await TransferScenario.BalanceAsync(teller, tryAccountId);

        var response = await teller.PostAsync("/ledger/transactions/convert", new
        {
            requestId = $"fx-reverse-{Guid.NewGuid()}",
            sourceAccountId = tryAccountId,
            targetAccountId = usdAccountId,
            amount = 100m,
            reference = Reference
        });

        // netTryAmount = 100 * (1 - 0,005) = 99,50 -> komisyon = 100 - 99,50 = 0,50
        // convertedAmount (USD) = round(99,50 / 34,50, 2) = 2,88
        response.GetProperty("convertedAmount").GetDecimal().Should().Be(2.88m);
        response.GetProperty("spreadIncome").GetDecimal().Should().Be(0.50m, "100,00 - 99,50");
        response.GetProperty("wasIdempotentReplay").GetBoolean().Should().BeFalse();

        (await TransferScenario.BalanceAsync(teller, tryAccountId)).Should().Be(tryBefore - 100m);
        (await TransferScenario.BalanceAsync(teller, usdAccountId)).Should().Be(usdBefore + 2.88m);
    }

    [Fact]
    public async Task Ters_yon_ayni_requestId_ile_tekrar_gonderim_yeni_kayit_uretmez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (_, tryAccountId) = await AccountsAsync(teller);
        var (usdAccountId, _) = await AccountsAsync(teller);
        var requestId = $"fx-reverse-idempotent-{Guid.NewGuid()}";

        var body = new
        {
            requestId, sourceAccountId = tryAccountId, targetAccountId = usdAccountId,
            amount = 50m, reference = Reference
        };

        await teller.PostAsync("/ledger/transactions/convert", body);
        var tryAfterFirst = await TransferScenario.BalanceAsync(teller, tryAccountId);

        var replay = await teller.PostAsync("/ledger/transactions/convert", body);
        replay.GetProperty("wasIdempotentReplay").GetBoolean().Should().BeTrue();

        (await TransferScenario.BalanceAsync(teller, tryAccountId)).Should().Be(
            tryAfterFirst, "tekrar gonderim ikinci kez para cekmemeli");
    }

    /// <summary>ASIL KANIT (ters yon): TRY bacagi artik KAYNAK'ken de gun sonu mutabakati hala dengeli.</summary>
    [Fact]
    public async Task Ters_yon_cevrim_sonrasi_gun_sonu_mutabakati_hala_dengelidir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (usdAccountId, tryAccountId) = await AccountsAsync(teller);

        await teller.PostAsync("/ledger/transactions/convert", new
        {
            requestId = $"fx-reverse-reconciliation-{Guid.NewGuid()}",
            sourceAccountId = tryAccountId,
            targetAccountId = usdAccountId,
            amount = 75m,
            reference = Reference
        });

        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);
        var endOfDay = await backOffice.PostAsync("/operations/end-of-day/run", new { });

        endOfDay.GetProperty("summary").GetProperty("isBalanced").GetBoolean().Should().BeTrue(
            "cevrimin ilk (TRY) bacagindaki komisyon bacagi dahil, her yevmiye kaydi KENDI icinde dengeli olmalidir");
    }

    /// <summary>Ikisi de TRY ya da ikisi de yabanci ise (yon belirsiz) hala reddedilir.</summary>
    [Fact]
    public async Task Iki_TRY_hesabi_arasinda_cevrim_reddedilir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (_, tryAccountId) = await AccountsAsync(teller);

        var accounts = await teller.GetAsync("/ledger/accounts?branchId=" + DemoSeedIds.Branches.Kadikoy);
        var otherTryAccountId = accounts.EnumerateArray()
            .Where(a => a.GetProperty("currency").GetString() == "TRY"
                        && a.GetProperty("accountId").GetGuid() != tryAccountId)
            .Select(a => a.GetProperty("accountId").GetGuid())
            .First();

        var response = await teller.PostRawAsync("/ledger/transactions/convert", new
        {
            requestId = $"fx-both-try-{Guid.NewGuid()}",
            sourceAccountId = tryAccountId,
            targetAccountId = otherTryAccountId,
            amount = 10m,
            reference = Reference
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("ledger.fx.unsupported_direction");
    }

    [Fact]
    public async Task Ayni_hesaba_cevrim_reddedilir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (usdAccountId, _) = await AccountsAsync(teller);

        var response = await teller.PostRawAsync("/ledger/transactions/convert", new
        {
            requestId = $"fx-same-account-{Guid.NewGuid()}",
            sourceAccountId = usdAccountId,
            targetAccountId = usdAccountId,
            amount = 10m,
            reference = Reference
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("ledger.fx.same_account");
    }

    /// <summary>Seed'deki Ayse Yilmaz'in doviz (USD) ve TRY hesaplarini doner.</summary>
    private static async Task<(Guid UsdAccountId, Guid TryAccountId)> AccountsAsync(BankOpsClient teller)
    {
        var accounts = await teller.GetAsync("/ledger/accounts?search=Ayse");
        var list = accounts.EnumerateArray().ToList();

        var usd = list.Single(a => a.GetProperty("currency").GetString() == "USD").GetProperty("accountId").GetGuid();
        var try_ = list.Single(a => a.GetProperty("currency").GetString() == "TRY").GetProperty("accountId").GetGuid();

        return (usd, try_);
    }
}
