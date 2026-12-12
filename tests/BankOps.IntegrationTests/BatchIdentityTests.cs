using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Quartz;

namespace BankOps.IntegrationTests;

/// <summary>
/// P0.3 — HTTP disinda calisan islerin kimligi ve korelasyonu.
/// <para>
/// Once gun sonundan dogan audit satirlarinda kullanici bilgisi bostu (<c>HttpContext</c> null
/// oldugu icin <c>UserId = Guid.Empty</c>, <c>IsAuthenticated = false</c>) ve korelasyon kimligi
/// her erisimde yeniden uretiliyordu. Yani gun sonunun denetim izi "kimin yaptigi belirsiz",
/// birbiriyle iliskisiz satirlardan olusuyordu.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class BatchIdentityTests(BankOpsApiFactory factory)
{
    private static readonly JobKey EndOfDayJob = new("end-of-day", "bankops");

    [Fact]
    public async Task Gun_sonu_job_i_audit_izini_system_kullanicisi_ve_tek_korelasyonla_birakir()
    {
        var auditor = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);

        var before = await BatchAuditEntriesAsync(auditor);
        var knownIds = before.Select(entry => entry.EventId).ToHashSet();

        await TriggerEndOfDayJobAsync();

        var fresh = await Eventually.ValueAsync(
            async () =>
            {
                var entries = await BatchAuditEntriesAsync(auditor);
                var added = entries.Where(entry => !knownIds.Contains(entry.EventId)).ToList();

                // Gun sonu en az iki olay yayinlar: EndOfDayCompleted + ReconciliationCompleted.
                return added.Count >= 2 ? added : null;
            },
            "zamanlanmış gün sonundan audit kaydı oluşmadı");

        fresh.Should().OnlyContain(entry => entry.UserName == SystemUser.SystemUserName,
            "HttpContext yokken kimlik SystemUser davranışına düşmelidir.");

        fresh.Select(entry => entry.CorrelationId).Distinct()
            .Should().HaveCount(1, "tek bir job çalışması tek bir korelasyon kimliği taşımalıdır.");

        fresh.Should().OnlyContain(entry => !string.IsNullOrWhiteSpace(entry.CorrelationId));
    }

    private async Task TriggerEndOfDayJobAsync()
    {
        var schedulerFactory = factory.Services.GetRequiredService<ISchedulerFactory>();
        var scheduler = await schedulerFactory.GetScheduler();

        await scheduler.TriggerJob(EndOfDayJob);
    }

    private static async Task<IReadOnlyList<AuditRow>> BatchAuditEntriesAsync(BankOpsClient auditor)
    {
        var log = await auditor.GetItemsAsync("/audit/log?module=BatchOps&take=50");

        return log.EnumerateArray()
            .Where(entry => entry.GetProperty("category").GetString() == "DomainEvent")
            .Select(entry => new AuditRow(
                entry.GetProperty("id").GetInt64(),
                ReadString(entry, "userName"),
                ReadString(entry, "correlationId")))
            .ToList();
    }

    private static string? ReadString(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private sealed record AuditRow(long EventId, string? UserName, string? CorrelationId);
}
