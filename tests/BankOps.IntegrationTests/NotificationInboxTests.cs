using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Contracts.Approval;

namespace BankOps.IntegrationTests;

/// <summary>
/// P1.4 — Bildirim kaliciligi.
/// <para>
/// Kritik iddia: <b>bildirim, kullanici o anda bagli olmasa bile kaybolmaz.</b> Bu testler
/// SignalR baglantisi HIC kurmadan calisir — tam da baglantisi olmayan kullanicinin
/// durumunu taklit ederler. Bildirim yalnizca yayin olsaydi buradaki her sorgu bos donerdi.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class NotificationInboxTests(BankOpsApiFactory factory)
{
    private static async Task<JsonElement> InboxAsync(BankOpsClient client, bool unreadOnly = false) =>
        await client.GetAsync($"/notifications?unreadOnly={unreadOnly.ToString().ToLowerInvariant()}&take=200");

    private static int UnreadCount(JsonElement inbox) => inbox.GetProperty("unreadCount").GetInt32();

    private static IEnumerable<JsonElement> Items(JsonElement inbox) =>
        inbox.GetProperty("items").EnumerateArray();

    private static JsonElement? FindByReference(JsonElement inbox, Guid referenceId) =>
        Items(inbox)
            .Where(item => item.TryGetProperty("referenceId", out var reference)
                           && reference.ValueKind != JsonValueKind.Null
                           && reference.GetGuid() == referenceId)
            .Select(item => (JsonElement?)item)
            .FirstOrDefault();

    [Fact]
    public async Task Onay_talebi_karar_verecek_kullanicinin_gelen_kutusuna_duser()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        // Teslim outbox uzerinden asenkrondur: sabit bekleme yerine kosul yoklanir.
        var item = await Eventually.ValueAsync(
            async () => FindByReference(await InboxAsync(manager), transfer.ApprovalRequestId)?.ToString(),
            $"onay talebi {transfer.ApprovalRequestId} mudurun gelen kutusuna dusmedi");

        using var document = JsonDocument.Parse(item);
        var notification = document.RootElement;

        notification.GetProperty("kind").GetString().Should().Be("approval.pending");
        notification.GetProperty("isRead").GetBoolean().Should().BeFalse();
        notification.GetProperty("deepLink").GetString().Should().Be("/approvals");

        // API null alanlari hic yazmaz (WhenWritingNull): okunmamis bildirimde anahtar YOKTUR.
        notification.TryGetProperty("readAtUtc", out _).Should().BeFalse();

        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);
    }

    [Fact]
    public async Task Karar_bildirimi_talebi_acan_kisiye_gider()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);
        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);

        await Eventually.TrueAsync(
            async () =>
            {
                var inbox = await InboxAsync(teller);
                var item = FindByReference(inbox, transfer.ApprovalRequestId);
                return item is not null && item.Value.GetProperty("kind").GetString() == "approval.decided";
            },
            "onay karari gise gorevlisinin gelen kutusuna dusmedi");
    }

    [Fact]
    public async Task Okundu_isaretlemek_rozeti_dusurur_ve_tekrar_edilebilir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        await Eventually.TrueAsync(
            async () => FindByReference(await InboxAsync(manager), transfer.ApprovalRequestId) is not null,
            "bildirim gelen kutusuna dusmedi");

        var before = await InboxAsync(manager);
        var unreadBefore = UnreadCount(before);
        unreadBefore.Should().BeGreaterThan(0);

        var notificationId = FindByReference(before, transfer.ApprovalRequestId)!
            .Value.GetProperty("notificationId").GetGuid();

        await manager.PostAsync($"/notifications/{notificationId}/read");

        var after = await InboxAsync(manager);
        UnreadCount(after).Should().Be(unreadBefore - 1);

        var read = FindByReference(after, transfer.ApprovalRequestId)!.Value;
        read.GetProperty("isRead").GetBoolean().Should().BeTrue();
        var firstReadAt = read.GetProperty("readAtUtc").GetDateTimeOffset();

        // Tekrarlanan istek hata DEGILDIR ve ilk okuma zamanini degistirmez.
        await manager.PostAsync($"/notifications/{notificationId}/read");

        var again = await InboxAsync(manager);
        UnreadCount(again).Should().Be(unreadBefore - 1);
        FindByReference(again, transfer.ApprovalRequestId)!
            .Value.GetProperty("readAtUtc").GetDateTimeOffset().Should().Be(firstReadAt);

        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);
    }

    [Fact]
    public async Task Okunmamis_filtresi_yalnizca_okunmamislari_doner()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        await Eventually.TrueAsync(
            async () => FindByReference(await InboxAsync(manager), transfer.ApprovalRequestId) is not null,
            "bildirim gelen kutusuna dusmedi");

        var cleared = await manager.PostAsync("/notifications/read-all");
        cleared.GetInt32().Should().BeGreaterThan(0);

        var unreadOnly = await InboxAsync(manager, unreadOnly: true);
        Items(unreadOnly).Should().BeEmpty();
        UnreadCount(unreadOnly).Should().Be(0);

        // Okunmus bildirimler SILINMEZ: gecmis, rozetten bagimsiz olarak durur.
        Items(await InboxAsync(manager)).Should().NotBeEmpty();

        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);
    }

    [Fact]
    public async Task Bir_kullanici_baskasinin_bildirimini_okundu_isaretleyemez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        await Eventually.TrueAsync(
            async () => FindByReference(await InboxAsync(manager), transfer.ApprovalRequestId) is not null,
            "bildirim gelen kutusuna dusmedi");

        var notificationId = FindByReference(await InboxAsync(manager), transfer.ApprovalRequestId)!
            .Value.GetProperty("notificationId").GetGuid();

        var response = await teller.PostRawAsync($"/notifications/{notificationId}/read");

        // "Yetkiniz yok" yerine "bulunamadi": aksi halde uc, baska kullanicilarin
        // bildirim kimliklerini dogrulayan bir sizinti kanali olurdu.
        response.StatusCode.Should().Be(System.Net.HttpStatusCode.NotFound);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("notification.not_found");

        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);
    }

    [Fact]
    public async Task Ayni_olay_ikinci_kez_teslim_edilirse_gelen_kutusunda_tekrarlanmaz()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        await Eventually.TrueAsync(
            async () => FindByReference(await InboxAsync(manager), transfer.ApprovalRequestId) is not null,
            "bildirim gelen kutusuna dusmedi");

        var countBefore = Items(await InboxAsync(manager)).Count();

        // Teslim "en az bir kez"dir: ayni olayi bilerek yeniden teslime ac.
        var outbox = new OutboxProbe(factory);
        var created = (await outbox.ForEventTypeAsync(typeof(ApprovalRequestCreatedIntegrationEvent)))
            .Last(message => message.Payload.Contains(
                transfer.ApprovalRequestId.ToString(), StringComparison.OrdinalIgnoreCase));

        await outbox.RedeliverAsync(created.Id);
        await outbox.WaitUntilProcessedAsync(created.Id);

        Items(await InboxAsync(manager)).Count()
            .Should().Be(countBefore, "ayni olayin ikinci teslimi ikinci satir uretmemelidir");

        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);
    }
}
