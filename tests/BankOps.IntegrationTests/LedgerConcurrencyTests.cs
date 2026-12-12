using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// P2.1 — idempotency ve eszamanlilik garantilerinin GERCEK veritabaninda kaniti.
/// <para>
/// Domain testleri bu iki konuyu ispatlayamaz: birincisi PostgreSQL primary key ihlaline,
/// ikincisi Marten'in optimistic concurrency token'ina dayanir. Ikisi de veritabani davranisidir.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class LedgerConcurrencyTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Ayni_requestId_ile_paralel_iki_yatirma_tek_kayit_uretir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);

        var balanceBefore = await TransferScenario.BalanceAsync(teller, accountId);
        var requestId = $"idempotency-race-{Guid.NewGuid()}";

        var body = new
        {
            requestId,
            accountId,
            amount = 2_000m,
            currency = "TRY",
            reference = "Idempotency yarısı"
        };

        // Ayni requestId ile AYNI ANDA iki istek.
        var first = teller.PostRawAsync("/ledger/transactions/deposit", body);
        var second = teller.PostRawAsync("/ledger/transactions/deposit", body);

        var responses = await Task.WhenAll(first, second);

        // Tasarim geregi yalnizca BIRI yazar: kaybeden taraf primary key ihlali alir ve
        // tum transaction geri alinir. Onemli olan, iki isteğin ikisinin birden YAZAMAMASIDIR.
        responses.Count(response => response.IsSuccessStatusCode)
            .Should().BeGreaterThan(0, "en az bir istek işlenmelidir.");

        // Tek para hareketi: bakiye yalnizca BIR kez artmis olmali.
        (await TransferScenario.BalanceAsync(teller, accountId))
            .Should().Be(balanceBefore + 2_000m, "aynı requestId ikinci bir event ÜRETMEZ.");

        // Ayni requestId ile yapilan sonraki her cagri, kayitli sonucu tekrar doner.
        var replay = await teller.PostAsync("/ledger/transactions/deposit", body);

        replay.GetProperty("wasIdempotentReplay").GetBoolean().Should().BeTrue();
        replay.GetProperty("balance").GetDecimal().Should().Be(balanceBefore + 2_000m);

        // Basarili yanitlarin hepsi AYNI islem kimligini tasir (deterministik TransactionId).
        var transactionIds = new List<Guid> { replay.GetProperty("transactionId").GetGuid() };

        foreach (var response in responses.Where(response => response.IsSuccessStatusCode))
        {
            var payload = await response.Content.ReadFromJsonAsync<JsonElement>();
            transactionIds.Add(payload.GetProperty("transactionId").GetGuid());
        }

        transactionIds.Distinct().Should().ContainSingle(
            "aynı requestId daima aynı TransactionId'yi üretir.");
    }

    [Fact]
    public async Task Ayni_hesaptan_paralel_iki_cekim_optimistic_concurrency_ile_korunur()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);

        // Iki cekim de tek basina gecebilsin diye fon yeterli birakilir:
        // testin konusu bakiye yetersizligi degil, AYNI STREAM'e es zamanli yazma.
        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"concurrency-fund-{Guid.NewGuid()}",
            accountId,
            amount = 20_000m,
            currency = "TRY",
            reference = "Concurrency testi fonu"
        });

        var balanceBefore = await TransferScenario.BalanceAsync(teller, accountId);

        object Withdrawal() => new
        {
            requestId = $"concurrency-withdraw-{Guid.NewGuid()}",
            accountId,
            amount = 1_000m,
            currency = "TRY",
            reference = "Es zamanlı çekim"
        };

        var responses = await Task.WhenAll(
            teller.PostRawAsync("/ledger/transactions/withdraw", Withdrawal()),
            teller.PostRawAsync("/ledger/transactions/withdraw", Withdrawal()));

        var succeeded = responses.Count(response => response.IsSuccessStatusCode);
        var conflicted = responses.Where(response => response.StatusCode == HttpStatusCode.Conflict).ToList();

        // Ya ikisi de sirayla yazildi (cakisma olmadi) ya da biri concurrency ile reddedildi.
        // Reddedilme durumunda hata kodu SOZLESMEYE UYGUN olmalidir.
        foreach (var conflict in conflicted)
        {
            (await BankOpsClient.ReadErrorCodeAsync(conflict))
                .Should().Be("ledger.concurrent_modification",
                    "eşzamanlı değişiklik stabil bir errorCode ile bildirilmelidir.");
        }

        succeeded.Should().BeGreaterThan(0, "en az bir çekim başarılı olmalıdır.");

        // Defter her kosulda tutarli: yalnizca BASARILI cekimler bakiyeden dusulur.
        (await TransferScenario.BalanceAsync(teller, accountId))
            .Should().Be(balanceBefore - (succeeded * 1_000m),
                "reddedilen çekim bakiyeye YANSIMAMALIDIR.");
    }
}
