using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// Aksiyon audit kaydi istek yolunu <c>entity_id</c>'ye yazar. Yolunda GUID olan uclar
/// (ornegin <c>/api/v1/loans/applications/{id}/submit</c>) 64 karakteri asar; sutun dar
/// kaldiginda kayit veritabaninda reddedilir ve filtre hatayi yuttugu icin islem basarili
/// gorunurken denetim izinde hic iz kalmaz. Bu test o sessiz kaybi yakalar.
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class AuditActionLengthTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Yolunda_guid_olan_istek_denetim_izine_yazilir()
    {
        var loanOfficer = await BankOpsClient.SignInAsync(factory, DemoUsers.LoanOfficerKadikoy);
        var auditor = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);

        var created = await loanOfficer.PostAsync("/loans/applications", new
        {
            customerName = "Denetim Uzunluk Testi",
            customerNationalId = "12345678901",
            requestedAmount = 50_000m,
            termMonths = 12,
            annualInterestRatePercent = 24m,
            monthlyIncome = 100_000m,
            existingMonthlyDebt = 0m,
            purpose = "Test"
        });

        var applicationId = created.GetProperty("applicationId").GetGuid();
        await loanOfficer.PostAsync($"/loans/applications/{applicationId}/submit");

        var path = $"{BankOpsClient.ApiRoot}/loans/applications/{applicationId}/submit";
        path.Length.Should().BeGreaterThan(64, "test eski sutun sinirini asan bir yol kullanmalidir");

        var entry = await Eventually.ValueAsync<string>(
            async () =>
            {
                var log = await auditor.GetItemsAsync(
                    $"/audit/log?eventType=Api.POST&entityId={Uri.EscapeDataString(path)}&take=5");

                return log.EnumerateArray()
                    .Select(row => row.GetProperty("entityId").GetString())
                    .FirstOrDefault();
            },
            "GUID içeren istek yolu denetim izine yazılmadı");

        entry.Should().Be(path);
    }
}
