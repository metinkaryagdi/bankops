using System.Net;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Outbox;

namespace BankOps.IntegrationTests;

/// <summary>
/// Dead letter yonetiminin davranissal kaniti.
/// <para>
/// Bugune kadar teslim edilemeyen bir olayin tek izi log satiriydi: operasyon ekibi ariza
/// olduğunu ancak birisi log'a bakarsa ogreniyordu ve kurtarma yolu <c>psql</c> ile elle
/// UPDATE atmakti. Burada sorulan sorular: (1) dusen mesaj listede gorunuyor mu ve
/// <b>neden</b> dustugu okunabiliyor mu, (2) yeniden teslime acilinca gercekten teslim
/// ediliyor mu, (3) <b>kim actigi</b> denetim izine yaziliyor mu?
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class OutboxDeadLetterTests(BankOpsApiFactory factory)
{
    private const string DeadLettersPath = "/operations/outbox/dead-letters";

    private readonly OutboxProbe _outbox = new(factory);

    /// <summary>
    /// Tuketiciyi deneme hakki bitene kadar patlatir; mesaj dead letter'a duser ama
    /// SONRAKI denemede basarili olacak sekilde silahlanir — boylece requeue'nun
    /// gercekten teslime yol actigi kanitlanabilir.
    /// </summary>
    private async Task<Guid> ArmDeadLetterAsync(string label)
    {
        FlakyConsumer.Arm(failureCount: BankOpsApiFactory.MaxOutboxAttempts);

        var messageId = await _outbox.EnqueueAsync(new AccountUnfrozenIntegrationEvent(
            AccountId: Guid.NewGuid(),
            AccountNumber: "TR0000000000000",
            Reason: $"{FlakyConsumer.Marker}: {label}",
            UnfrozenByUserId: Guid.NewGuid()));

        await Eventually.TrueAsync(
            async () => await _outbox.FindAsync(messageId) is { Status: OutboxMessageStatus.Abandoned },
            $"mesaj {messageId} dead letter'a düşmedi");

        return messageId;
    }

    private static JsonElement FindItem(JsonElement page, Guid messageId) =>
        page.GetProperty("items").EnumerateArray()
            .Single(item => item.GetProperty("messageId").GetGuid() == messageId);

    [Fact]
    public async Task Dusen_mesaj_neden_dustugu_ile_birlikte_listelenir()
    {
        var messageId = await ArmDeadLetterAsync("listeleme");

        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);
        var page = await backOffice.GetAsync($"{DeadLettersPath}?take=200");

        page.GetProperty("totalCount").GetInt32().Should().BeGreaterThan(0);

        var item = FindItem(page, messageId);

        item.GetProperty("eventType").GetString()
            .Should().Be(typeof(AccountUnfrozenIntegrationEvent).FullName);
        item.GetProperty("sourceModule").GetString().Should().Be("Ledger");
        item.GetProperty("attemptCount").GetInt32().Should().Be(BankOpsApiFactory.MaxOutboxAttempts);
        item.GetProperty("lastError").GetString().Should().Contain("Kasıtlı tüketici hatası");

        // Korelasyon kimligi olmadan operator, dusen olayi doguran istegi audit'te bulamaz.
        item.GetProperty("correlationId").GetString().Should().NotBeNullOrWhiteSpace();

        // Payload olmadan "bu mesaj neydi" sorusu cevapsiz kalirdi.
        item.GetProperty("payload").GetString().Should().Contain(FlakyConsumer.Marker);
    }

    [Fact]
    public async Task Yeniden_teslime_acilan_mesaj_gercekten_teslim_edilir()
    {
        var messageId = await ArmDeadLetterAsync("yeniden teslim");

        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);
        var response = await backOffice.PostAsync($"{DeadLettersPath}/{messageId}/requeue");

        response.GetProperty("previousAttemptCount").GetInt32()
            .Should().Be(BankOpsApiFactory.MaxOutboxAttempts);
        response.GetProperty("previousError").GetString().Should().Contain("Kasıtlı tüketici hatası");

        await _outbox.WaitUntilProcessedAsync(messageId);

        var delivered = await _outbox.FindAsync(messageId);

        // Sayac SIFIRLANMASAYDI dispatcher satiri alir almaz "deneme hakki bitmis" der ve
        // ilk hatada tekrar dead letter yapardi; yani dugme tek bir hak bile vermezdi.
        delivered!.AttemptCount.Should().Be(1, "yeniden teslim taze bir deneme hakkıyla başlar");
        delivered.LastError.Should().BeNull("başarılı teslim önceki hatayı temizler");

        // Ve mesaj listeden dusmus olmali.
        var page = await backOffice.GetAsync($"{DeadLettersPath}?take=200");
        page.GetProperty("items").EnumerateArray()
            .Should().NotContain(item => item.GetProperty("messageId").GetGuid() == messageId);
    }

    [Fact]
    public async Task Kim_yeniden_teslime_actigi_denetim_izine_yazilir()
    {
        var messageId = await ArmDeadLetterAsync("audit");

        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);
        await backOffice.PostAsync($"{DeadLettersPath}/{messageId}/requeue");

        var entry = await Eventually.ValueAsync<string>(
            async () =>
            {
                var log = await backOffice.GetItemsAsync(
                    $"/audit/log?eventType=Outbox.DeadLetterRequeued&entityId={messageId}&take=10");

                return log.EnumerateArray()
                    .Select(row => row.GetProperty("userName").GetString())
                    .FirstOrDefault();
            },
            "requeue aksiyonu denetim izine yazılmadı");

        entry.Should().Be(DemoUsers.BackOffice, "denetim izi aksiyonu YAPAN kişiyi taşımalıdır");

        await _outbox.WaitUntilProcessedAsync(messageId);
    }

    [Fact]
    public async Task Halihazirda_teslim_edilmis_mesaj_yeniden_teslime_acilamaz()
    {
        // Normal is akisindan dogan, basariyla islenmis bir mesaj.
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);

        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"dead-letter-guard-{Guid.NewGuid()}",
            accountId,
            amount = 250m,
            currency = "TRY",
            reference = "Dead letter koruması"
        });

        await _outbox.WaitUntilDrainedAsync();

        var processed = (await _outbox.ForEventTypeAsync(typeof(MoneyMovementRecordedIntegrationEvent)))[^1];

        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);
        var response = await backOffice.PostRawAsync($"{DeadLettersPath}/{processed.Id}/requeue");

        response.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("batch.outbox.not_dead_lettered");

        (await _outbox.FindAsync(processed.Id))!.Status
            .Should().Be(OutboxMessageStatus.Processed, "reddedilen istek satıra dokunmamalıdır");
    }

    [Fact]
    public async Task Olmayan_mesaj_icin_404_doner()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);
        var response = await backOffice.PostRawAsync($"{DeadLettersPath}/{Guid.NewGuid()}/requeue");

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("batch.outbox.message_not_found");
    }

    /// <summary>
    /// Yeniden teslim, modul sinirlarini asan yan etkileri elle tetikler. Gise gorevlisinin
    /// bu yuzeye erisimi olmamalidir — yetki kontrolu ekranin gizlenmesinde degil policy'dedir.
    /// </summary>
    [Fact]
    public async Task Gise_gorevlisi_dead_letter_yuzeyine_erisemez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        var list = await teller.Http.GetAsync($"{BankOpsClient.ApiRoot}{DeadLettersPath}");
        list.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var requeue = await teller.PostRawAsync($"{DeadLettersPath}/{Guid.NewGuid()}/requeue");
        requeue.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }
}
