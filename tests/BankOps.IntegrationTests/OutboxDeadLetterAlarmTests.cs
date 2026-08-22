using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Outbox;

namespace BankOps.IntegrationTests;

/// <summary>
/// Dead-letter alarmi: bir mesaj <c>Abandoned</c>'a dustugunde kimse haberdar olmuyordu —
/// ekrani (<c>/outbox</c>) acan goruyordu. Bugun dispatcher, mesaji terk ederken BackOffice
/// rolune dogrudan (outbox'i KULLANMADAN, bkz. <c>OutboxDispatcher.RaiseDeadLetterAlarmAsync</c>)
/// bir bildirim dusurur.
/// <para>
/// Sorulan sorular: (1) alarm gercekten BackOffice'in gelen kutusuna dusuyor mu, (2) yetkisiz
/// bir role (Teller) gitmiyor mu, (3) ayni ariza dalgasinda birden fazla mesaj dusse bile
/// TEK bir alarm satiri mi uretiliyor (esikleme/gruplama).
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class OutboxDeadLetterAlarmTests(BankOpsApiFactory factory)
{
    private readonly OutboxProbe _outbox = new(factory);

    private static IEnumerable<JsonElement> Items(JsonElement inbox) =>
        inbox.GetProperty("items").EnumerateArray();

    private static IEnumerable<JsonElement> AlarmItems(JsonElement inbox) =>
        Items(inbox).Where(item => item.GetProperty("kind").GetString() == "batch.outbox-dead-letter");

    /// <summary>Tuketiciyi deneme hakki bitene kadar patlatir; mesaj dead letter'a duser.</summary>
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
            $"mesaj {messageId} dead letter'a dusmedi");

        return messageId;
    }

    [Fact]
    public async Task Dead_letter_BackOffice_gelen_kutusuna_kritik_alarm_dusurur()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        await ArmDeadLetterAsync("alarm-temel");

        var item = await Eventually.ValueAsync(
            async () =>
            {
                var inbox = await backOffice.GetAsync("/notifications?take=200");
                var latest = AlarmItems(inbox).FirstOrDefault();
                return latest.ValueKind == JsonValueKind.Undefined ? (string?)null : latest.ToString();
            },
            "dead letter alarmi BackOffice gelen kutusuna dusmedi");

        using var document = JsonDocument.Parse(item);
        var notification = document.RootElement;

        notification.GetProperty("severity").GetString().Should().Be("Critical");
        notification.GetProperty("deepLink").GetString().Should().Be("/outbox");
        notification.GetProperty("body").GetString().Should().Contain("AccountUnfrozenIntegrationEvent");
    }

    [Fact]
    public async Task Gise_gorevlisi_dead_letter_alarmini_almaz()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var countBefore = AlarmItems(await teller.GetAsync("/notifications?take=200")).Count();

        await ArmDeadLetterAsync("alarm-yetkisiz");

        // Alarmin BackOffice'e ULASTIGINI baska bir testte zaten kanitliyoruz; burada
        // yalnizca kisa bir sure bekleyip gise gorevlisinin kutusunun DEGISMEDIGINI
        // dogrulamak yeterli (negatif bir iddia icin sonsuza kadar bekleyemeyiz).
        await Task.Delay(TimeSpan.FromSeconds(1));

        AlarmItems(await teller.GetAsync("/notifications?take=200")).Count().Should().Be(countBefore);
    }

    /// <summary>
    /// Esikleme/gruplama: alarmin korelasyonu mesajin DEGIL, 5 dakikalik bir zaman
    /// penceresinin kimligidir — ayni pencerede dusen ikinci bir mesaj gelen kutusunun
    /// var olan tekrar-anahtari korumasi sayesinde IKINCI bir satir uretmez.
    /// </summary>
    [Fact]
    public async Task Ayni_pencerede_birden_fazla_dead_letter_tek_alarma_toplanir()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        await ArmDeadLetterAsync("alarm-grup-1");

        await Eventually.TrueAsync(
            async () => AlarmItems(await backOffice.GetAsync("/notifications?take=200")).Any(),
            "ilk alarm hic dusmedi");

        var countAfterFirst = AlarmItems(await backOffice.GetAsync("/notifications?take=200")).Count();

        await ArmDeadLetterAsync("alarm-grup-2");

        // Ikinci mesaj de gercekten dead letter'a dustu (ArmDeadLetterAsync bunu zaten
        // bekliyor); simdi kisa bir sure daha bekleyip alarm sayisinin ARTMADIGINI gor.
        await Task.Delay(TimeSpan.FromSeconds(1));

        AlarmItems(await backOffice.GetAsync("/notifications?take=200")).Count().Should().Be(
            countAfterFirst, "ayni 5 dakikalik pencerede ikinci mesaj ikinci bir alarm uretmemeli");
    }
}
