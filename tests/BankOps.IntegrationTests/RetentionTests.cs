using System.Net;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Modules.Notification.Domain;
using BankOps.Modules.Notification.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Notification;
using BankOps.Shared.Infrastructure.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.IntegrationTests;

/// <summary>
/// P3 — Saklama politikasi.
/// <para>
/// Kritik iddia: temizlik <b>gurultuyu</b> siler, <b>kaniti</b> degil. Islenmis outbox
/// mesajlari gider ama teslim edilemeyen (dead letter) mesajlar kalir; okunmus bildirimler
/// gider ama kullanicinin henuz gormedigi bildirim yasindan bagimsiz olarak kalir.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class RetentionTests(BankOpsApiFactory factory)
{
    private static async Task<JsonElement> RunRetentionAsync(BankOpsClient backOffice) =>
        await backOffice.PostAsync("/operations/retention/run");

    private static JsonElement PolicyFor(JsonElement result, string tableName) =>
        result.GetProperty("policies").EnumerateArray()
            .Single(policy => policy.GetProperty("name").GetString() == tableName);

    [Fact]
    public async Task Saklama_calismasi_her_politikayi_ayri_ayri_raporlar()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        var result = await RunRetentionAsync(backOffice);

        var names = result.GetProperty("policies").EnumerateArray()
            .Select(policy => policy.GetProperty("name").GetString())
            .ToList();

        // Her modul KENDI politikasini kaydeder; batch tarafi hangi tablolar oldugunu bilmez.
        names.Should().Contain("outbox.outbox_messages");
        names.Should().Contain("notification.notification_inbox");
        names.Should().Contain("compliance.transaction_observations");

        result.GetProperty("policies").EnumerateArray()
            .Should().OnlyContain(policy => policy.GetProperty("succeeded").GetBoolean());
    }

    [Fact]
    public async Task Saklama_calismasi_yalnizca_back_office_rolune_acik()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        var response = await teller.PostRawAsync("/operations/retention/run");

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Islenmis_outbox_mesaji_silinir_ama_dead_letter_korunur()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        var deadLetterId = Guid.NewGuid();
        var processedId = Guid.NewGuid();
        var longAgo = DateTimeOffset.UtcNow.AddDays(-400);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();

            // Ikisi de saklama suresinden COK daha eski; tek fark durumlari.
            dbContext.Messages.AddRange(
                new OutboxMessage
                {
                    Id = processedId,
                    EventType = "BankOps.Retention.Test.Processed",
                    Payload = "{}",
                    SourceModule = "Test",
                    OccurredAtUtc = longAgo,
                    Status = OutboxMessageStatus.Processed,
                    ProcessedAtUtc = longAgo,
                    NextAttemptAtUtc = longAgo
                },
                new OutboxMessage
                {
                    Id = deadLetterId,
                    EventType = "BankOps.Retention.Test.DeadLetter",
                    Payload = "{}",
                    SourceModule = "Test",
                    OccurredAtUtc = longAgo,
                    Status = OutboxMessageStatus.Abandoned,
                    ProcessedAtUtc = longAgo,
                    AttemptCount = 8,
                    LastError = "Kasıtlı dead letter",
                    NextAttemptAtUtc = longAgo
                });

            await dbContext.SaveChangesAsync();
        }

        var result = await RunRetentionAsync(backOffice);
        PolicyFor(result, "outbox.outbox_messages").GetProperty("removedCount").GetInt32()
            .Should().BeGreaterThan(0);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var outbox = verifyScope.ServiceProvider.GetRequiredService<OutboxDbContext>();

        (await outbox.Messages.AnyAsync(m => m.Id == processedId))
            .Should().BeFalse("işlenmiş ve süresi dolmuş mesaj gürültüdür");

        // Teslim edilememis bir olayin temizlik yuzunden yok olmasi, outbox'in butun
        // varlik sebebini cokertirdi.
        (await outbox.Messages.AnyAsync(m => m.Id == deadLetterId))
            .Should().BeTrue("dead letter elle müdahale bekler, silinemez");

        // Test artigini birak: dead letter smoke test/outbox saglik kontrolunu bozmasin.
        await outbox.Messages.Where(m => m.Id == deadLetterId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Okunmus_bildirim_silinir_okunmamis_yasindan_bagimsiz_korunur()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        var userId = Guid.NewGuid();
        var longAgo = DateTimeOffset.UtcNow.AddDays(-400);

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<NotificationDbContext>();

            var read = NotificationInboxItem.For(
                userId, $"retention-read-{Guid.NewGuid():N}",
                new NotificationMessage("test.read", "Okunmuş", "gövde", NotificationSeverity.Info), longAgo);
            read.MarkRead(longAgo);

            var unread = NotificationInboxItem.For(
                userId, $"retention-unread-{Guid.NewGuid():N}",
                new NotificationMessage("test.unread", "Okunmamış", "gövde", NotificationSeverity.Info), longAgo);

            dbContext.Inbox.AddRange(read, unread);
            await dbContext.SaveChangesAsync();
        }

        await RunRetentionAsync(backOffice);

        await using var verifyScope = factory.Services.CreateAsyncScope();
        var inbox = verifyScope.ServiceProvider.GetRequiredService<NotificationDbContext>();
        var remaining = await inbox.Inbox.Where(i => i.UserId == userId).ToListAsync();

        // Olcut yas DEGIL durumdur: gormedigi bir haberi kullanicidan almak "temizlik" degildir.
        remaining.Should().ContainSingle();
        remaining[0].Kind.Should().Be("test.unread");

        await inbox.Inbox.Where(i => i.UserId == userId).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Guncel_veri_saklama_suresi_icinde_oldugu_icin_silinmez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        // Taze bir gozlem uret (AML tarama zinciri outbox uzerinden yazar).
        var (source, _) = await TransferScenario.CustomerAccountsAsync(teller);
        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"retention-{Guid.NewGuid()}",
            accountId = source,
            amount = 1_234m,
            currency = "TRY",
            reference = "Saklama testi"
        });

        var result = await RunRetentionAsync(backOffice);
        var compliance = PolicyFor(result, "compliance.transaction_observations");

        compliance.GetProperty("removedCount").GetInt32()
            .Should().Be(0, "365 günlük saklama süresi içindeki gözlemler silinmez");

        // Kural motorunun gecmis penceresi saklama suresinin ALT SINIRIDIR.
        compliance.GetProperty("retentionDays").GetInt32().Should().BeGreaterThanOrEqualTo(30);
    }
}
