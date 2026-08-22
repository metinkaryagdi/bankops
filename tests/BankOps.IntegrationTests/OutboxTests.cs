using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Outbox;

namespace BankOps.IntegrationTests;

/// <summary>
/// P0.1 — transactional outbox'in davranissal kaniti.
/// <para>
/// Sorulan sorular: (1) is verisi yazildiginda olay da yazildi mi, (2) tuketici patlarsa
/// olay kayboluyor mu yoksa ustel geri cekilmeyle yeniden mi deneniyor, (3) ayni olay iki kez
/// teslim edilirse tuketiciler ikinci kez yan etki uretiyor mu?
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class OutboxTests(BankOpsApiFactory factory)
{
    private readonly OutboxProbe _outbox = new(factory);

    [Fact]
    public async Task Para_hareketi_olayi_is_verisiyle_birlikte_outbox_a_yazilir_ve_teslim_edilir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);

        var before = (await _outbox.ForEventTypeAsync(typeof(MoneyMovementRecordedIntegrationEvent))).Count;

        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"outbox-test-{Guid.NewGuid()}",
            accountId,
            amount = 1_500m,
            currency = "TRY",
            reference = "Outbox testi"
        });

        var messages = await Eventually.ValueAsync(
            async () =>
            {
                var rows = await _outbox.ForEventTypeAsync(typeof(MoneyMovementRecordedIntegrationEvent));
                return rows.Count > before ? rows : null;
            },
            "para hareketi olayi outbox'a yazilmadi");

        var written = messages[^1];
        written.SourceModule.Should().Be("Ledger");
        written.Payload.Should().Contain("1500");

        await _outbox.WaitUntilProcessedAsync(written.Id);
    }

    [Fact]
    public async Task Tuketici_patlarsa_mesaj_kaybolmaz_ustel_geri_cekilmeyle_yeniden_denenir()
    {
        FlakyConsumer.Arm(failureCount: 2);

        var messageId = await _outbox.EnqueueAsync(new AccountUnfrozenIntegrationEvent(
            AccountId: Guid.NewGuid(),
            AccountNumber: "TR0000000000000",
            Reason: $"{FlakyConsumer.Marker}: ilk iki denemede patla",
            UnfrozenByUserId: Guid.NewGuid()));

        // Ilk deneme basarisiz: mesaj Pending KALIR (kaybolmaz), sayac artar, hata kaydedilir.
        var retried = await Eventually.ValueAsync(
            async () =>
            {
                var message = await _outbox.FindAsync(messageId);
                return message is { Status: OutboxMessageStatus.Pending, AttemptCount: > 0 } ? message : null;
            },
            "basarisiz mesaj yeniden deneme icin isaretlenmedi");

        retried.LastError.Should().Contain("Kasitli tuketici hatasi");

        // Ucuncu denemede tuketici basarili olur.
        await _outbox.WaitUntilProcessedAsync(messageId);

        FlakyConsumer.Attempts.Should().Be(3, "iki basarisiz deneme + bir basarili teslim beklenir");

        var processed = await _outbox.FindAsync(messageId);
        processed!.AttemptCount.Should().Be(3);
        processed.ProcessedAtUtc.Should().NotBeNull();
    }

    [Fact]
    public async Task Cozulemeyen_event_tipi_sonsuz_donguye_girmez_dogrudan_dead_letter_olur()
    {
        var messageId = await _outbox.EnqueueRawAsync(
            eventType: "BankOps.Shared.Contracts.Ledger.ArtikVarOlmayanEvent",
            payloadJson: """{"accountId":"00000000-0000-0000-0000-000000000001"}""",
            sourceModule: "Ledger");

        await Eventually.TrueAsync(
            async () => await _outbox.FindAsync(messageId) is { Status: OutboxMessageStatus.Abandoned },
            "cozulemeyen tip dead letter'a dusmedi");

        var abandoned = await _outbox.FindAsync(messageId);
        abandoned!.LastError.Should().Contain("cozulemedi");
        abandoned.AttemptCount.Should().Be(1, "tipi cozulemeyen mesaji yeniden denemek anlamsizdir.");
    }

    /// <summary>
    /// "En az bir kez" teslimin bedeli: ayni mesaj iki kez gelebilir. Bunun guvenli olmasi
    /// tuketicilerin idempotent olmasina baglidir — Ledger burada <c>:approved</c>
    /// idempotency anahtarini kullanir.
    /// </summary>
    [Fact]
    public async Task Ayni_onay_olayi_iki_kez_teslim_edilirse_transfer_ikinci_kez_islenmez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);
        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);

        var sourceAfterFirst = await TransferScenario.BalanceAsync(teller, transfer.SourceAccountId);
        var targetAfterFirst = await TransferScenario.BalanceAsync(teller, transfer.TargetAccountId);

        // Onay olayini bul ve yeniden teslime ac.
        var grantedMessages = await _outbox.ForEventTypeAsync(typeof(ApprovalGrantedIntegrationEvent));
        var granted = grantedMessages.Last(message =>
            message.Payload.Contains(transfer.TransactionId.ToString(), StringComparison.OrdinalIgnoreCase));

        await _outbox.RedeliverAsync(granted.Id);
        await _outbox.WaitUntilProcessedAsync(granted.Id);

        (await TransferScenario.BalanceAsync(teller, transfer.SourceAccountId))
            .Should().Be(sourceAfterFirst, "ikinci teslim yeni bir borc kaydi uretmemelidir.");

        (await TransferScenario.BalanceAsync(teller, transfer.TargetAccountId))
            .Should().Be(targetAfterFirst, "ikinci teslim yeni bir alacak kaydi uretmemelidir.");
    }

    [Fact]
    public void Ustel_geri_cekilme_ust_sinira_kadar_ikiye_katlanir()
    {
        var options = new OutboxOptions
        {
            BaseBackoff = TimeSpan.FromSeconds(2),
            MaxBackoff = TimeSpan.FromMinutes(1)
        };

        options.BackoffFor(1).Should().Be(TimeSpan.FromSeconds(2));
        options.BackoffFor(2).Should().Be(TimeSpan.FromSeconds(4));
        options.BackoffFor(3).Should().Be(TimeSpan.FromSeconds(8));
        options.BackoffFor(4).Should().Be(TimeSpan.FromSeconds(16));
        options.BackoffFor(5).Should().Be(TimeSpan.FromSeconds(32));

        // Tavan: sonsuza kadar buyumez.
        options.BackoffFor(6).Should().Be(TimeSpan.FromMinutes(1));
        options.BackoffFor(50).Should().Be(TimeSpan.FromMinutes(1));
    }
}
