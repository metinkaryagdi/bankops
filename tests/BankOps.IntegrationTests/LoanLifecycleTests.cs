using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// P2.1 — kredi sureci ucdan uca: basvuru → skor → yonlendirme → onay → kullandirim →
/// deftere cift tarafli kayit.
/// <para>
/// Bu zincirin degeri, IKI MODULUN birbirini tanimadan calistigini gostermesidir:
/// Loan defteri bilmez (yalnizca <c>ILedgerService</c>), Approval krediyi bilmez
/// (yalnizca opak payload).
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class LoanLifecycleTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Esik_ustu_kredi_onaydan_gecer_ve_kullandirim_deftere_islenir()
    {
        var loanOfficer = await BankOpsClient.SignInAsync(factory, DemoUsers.LoanOfficerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        var (targetAccountId, _) = await TransferScenario.CustomerAccountsAsync(teller);
        var balanceBefore = await TransferScenario.BalanceAsync(teller, targetAccountId);

        const decimal amount = 250_000m;

        // 1) Basvuru — esigin (100.000) ustunde, saglam gelir/borc orani.
        var created = await loanOfficer.PostAsync("/loans/applications", new
        {
            customerName = "Entegrasyon Testi AS",
            customerNationalId = "12345678901",
            requestedAmount = amount,
            termMonths = 36,
            annualInterestRatePercent = 24m,
            monthlyIncome = 400_000m,
            existingMonthlyDebt = 5_000m,
            purpose = "İşletme sermayesi"
        });

        var applicationId = created.GetProperty("applicationId").GetGuid();

        // 2) Degerlendirmeye al ve skorla.
        await loanOfficer.PostAsync($"/loans/applications/{applicationId}/submit");

        var scoring = await loanOfficer.PostAsync($"/loans/applications/{applicationId}/score");
        scoring.GetProperty("resultingStatus").GetString()
            .Should().Be("RiskScored", "yüksek gelirli başvuru otomatik reddedilmemelidir.");

        // 3) Karara yonlendir — esik ustunde oldugu icin mudur onayina duser.
        var routing = await loanOfficer.PostAsync($"/loans/applications/{applicationId}/route");
        routing.GetProperty("status").GetString().Should().Be("PendingApproval");

        var approvalRequestId = routing.GetProperty("approvalRequestId").GetGuid();

        // 4) Mudur onaylar; karar Loan modulune outbox uzerinden ulasir.
        await TransferScenario.WaitUntilPendingAsync(manager, approvalRequestId);
        await manager.PostAsync($"/approvals/{approvalRequestId}/approve", new { comment = "Uygundur" });

        await Eventually.TrueAsync(
            async () =>
            {
                var detail = await loanOfficer.GetAsync($"/loans/applications/{applicationId}");
                return detail.GetProperty("status").GetString() == "Approved";
            },
            "onay kararı kredi başvurusuna yansımadı");

        // 5) Kullandirim — Loan, Ledger'in tablosuna degil sozlesmesine yazar.
        var disbursement = await loanOfficer.PostAsync(
            $"/loans/applications/{applicationId}/disburse", new { targetAccountId });

        disbursement.GetProperty("ledgerTransactionId").GetGuid().Should().NotBeEmpty();

        (await TransferScenario.BalanceAsync(teller, targetAccountId))
            .Should().Be(balanceBefore + amount, "kullandırım müşteri hesabını alacaklandırır.");

        // 6) Ayni kredi iki kez kullandirilmaz (idempotency anahtari basvuru kimliginden turer).
        var detailAfter = await loanOfficer.GetAsync($"/loans/applications/{applicationId}");
        detailAfter.GetProperty("status").GetString().Should().Be("Disbursed");
    }

    [Fact]
    public async Task Yuksek_borc_gelir_oranli_basvuru_otomatik_reddedilir()
    {
        var loanOfficer = await BankOpsClient.SignInAsync(factory, DemoUsers.LoanOfficerKadikoy);

        var created = await loanOfficer.PostAsync("/loans/applications", new
        {
            customerName = "Riskli Başvuru",
            customerNationalId = "10987654321",
            requestedAmount = 400_000m,
            termMonths = 12,
            annualInterestRatePercent = 45m,
            monthlyIncome = 15_000m,
            existingMonthlyDebt = 12_000m,
            purpose = "Borç kapatma"
        });

        var applicationId = created.GetProperty("applicationId").GetGuid();

        await loanOfficer.PostAsync($"/loans/applications/{applicationId}/submit");

        var scoring = await loanOfficer.PostAsync($"/loans/applications/{applicationId}/score");

        scoring.GetProperty("resultingStatus").GetString()
            .Should().Be("Rejected", "skor otomatik red eşiğinin altında kalmalıdır.");

        scoring.GetProperty("score").GetInt32().Should().BeLessThan(40);
    }
}
