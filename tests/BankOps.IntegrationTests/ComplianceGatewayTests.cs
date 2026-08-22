using System.Net;
using System.Text.Json;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Contracts.Seeding;

namespace BankOps.IntegrationTests;

/// <summary>
/// P1.2 + P1.3 — uyum kisiti ve demo uyum kuyrugu.
/// <para>
/// Kisit yalnizca CIKIS yonlu hareketlerde ve yalnizca acik <c>Critical</c> kayitta uygulanir.
/// AML taramasi hala asenkrondur; burada sorgulanan sey tarama degil, insan tarafindan
/// siniflandirilmis bir kaydin DURUMUDUR.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class ComplianceGatewayTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Demo_uyum_kuyrugu_uc_farkli_siddet_seviyesiyle_dolu_gelir()
    {
        var complianceOfficer = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);

        var cases = await complianceOfficer.GetAsync("/compliance/cases?status=Open&take=50");
        var rows = cases.EnumerateArray().ToList();

        rows.Should().NotBeEmpty("demo acildiginda uyum kuyrugu bos olmamalidir.");

        var severities = rows.Select(row => row.GetProperty("severity").GetString()).ToList();

        severities.Should().Contain("Critical");
        severities.Should().Contain("High");
        severities.Should().Contain("Medium");

        // Kayitlarin dayandigi gozlemler de yazilmis olmali.
        var criticalCase = rows.First(row => row.GetProperty("severity").GetString() == "Critical");
        var accountId = criticalCase.GetProperty("accountId").GetGuid();

        var observations = await complianceOfficer.GetAsync($"/compliance/accounts/{accountId}/observations");
        observations.EnumerateArray().Should().NotBeEmpty(
            "gozlemsiz bir suphe kaydi 'nereden cikti bu' sorusunu cevapsiz birakirdi.");
    }

    [Fact]
    public async Task Acik_kritik_uyum_kaydi_olan_hesaptan_para_cikisi_reddedilir()
    {
        // Acme Lojistik Besiktas subesindedir; sube kisiti testin konusu degil.
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerBesiktas);
        var restrictedAccountId = DemoSeedIds.Accounts.AcmeLtd;

        var response = await teller.PostRawAsync("/ledger/transactions/withdraw", new
        {
            requestId = $"compliance-block-{Guid.NewGuid()}",
            accountId = restrictedAccountId,
            amount = 100m,
            currency = "TRY",
            reference = "Kritik uyum kaydi olan hesaptan cekim"
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("ledger.compliance_restricted");
    }

    [Fact]
    public async Task Kritik_kayit_olan_hesaba_para_GIRISI_engellenmez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerBesiktas);
        var restrictedAccountId = DemoSeedIds.Accounts.AcmeLtd;

        var before = await TransferScenario.BalanceAsync(teller, restrictedAccountId);

        // Para GIRISI bir uyum tedbiri degildir: musterinin parasini alamamak yeni bir problemdir.
        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"compliance-inbound-{Guid.NewGuid()}",
            accountId = restrictedAccountId,
            amount = 250m,
            currency = "TRY",
            reference = "Kisitli hesaba giris"
        });

        (await TransferScenario.BalanceAsync(teller, restrictedAccountId)).Should().Be(before + 250m);
    }

    [Fact]
    public async Task Kritik_olmayan_kayitlar_islemi_engellemez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerBesiktas);

        // Zeynep Kaya hesabinda yalnizca Medium seviyeli bir kayit var.
        var accountId = DemoSeedIds.Accounts.ZeynepKaya;

        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"compliance-medium-fund-{Guid.NewGuid()}",
            accountId,
            amount = 1_000m,
            currency = "TRY",
            reference = "Cekim icin fon"
        });

        var response = await teller.PostRawAsync("/ledger/transactions/withdraw", new
        {
            requestId = $"compliance-medium-{Guid.NewGuid()}",
            accountId,
            amount = 100m,
            currency = "TRY",
            reference = "Medium seviyeli kayit engellemez"
        });

        response.IsSuccessStatusCode.Should().BeTrue(
            "yalnizca acik ve KRITIK kayitlar cikis islemini durdurur; " +
            $"yanit: {await response.Content.ReadAsStringAsync()}");
    }

    /// <summary>
    /// Suphe kaydinin kapatilmasi IKINCI bir uyum uzmaninin onayini gerektirir —
    /// serbest birakma tek kisinin insiyatifinde degildir.
    /// </summary>
    [Fact]
    public async Task Suphe_kaydinin_kapatilmasi_ikinci_uzmanin_onayina_duser()
    {
        var officer = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);
        var seniorOfficer = await BankOpsClient.SignInAsync(factory, DemoUsers.SeniorComplianceOfficer);

        var cases = await officer.GetAsync("/compliance/cases?status=Open&take=50");

        // Kisit testlerini bozmamak icin KRITIK OLMAYAN bir kayit secilir.
        var target = cases.EnumerateArray()
            .First(row => row.GetProperty("severity").GetString() != "Critical");

        var caseId = target.GetProperty("caseId").GetGuid();

        await officer.PostAsync($"/compliance/cases/{caseId}/start-review");

        var release = await officer.PostAsync($"/compliance/cases/{caseId}/request-release", new
        {
            notes = "Musteri belgeleri incelendi, islem ticari faaliyetle uyumlu bulundu."
        });

        release.GetProperty("status").GetString().Should().Be("PendingRelease");

        var approvalRequestId = release.GetProperty("approvalRequestId").GetGuid();
        await TransferScenario.WaitUntilPendingAsync(seniorOfficer, approvalRequestId);

        // Talebi ACAN uzman kendi talebini onaylayamaz (gorevler ayriligi).
        var selfApproval = await officer.PostRawAsync(
            $"/approvals/{approvalRequestId}/approve", new { comment = "kendim onayliyorum" });

        selfApproval.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await BankOpsClient.ReadErrorCodeAsync(selfApproval)).Should().Be("approval.segregation_of_duties");

        // Ikinci uzman onaylar; kayit kapanir.
        await seniorOfficer.PostAsync(
            $"/approvals/{approvalRequestId}/approve", new { comment = "Inceleme yeterli" });

        await Eventually.TrueAsync(
            async () =>
            {
                var detail = await officer.GetAsync("/compliance/cases?take=50");
                return detail.EnumerateArray()
                    .Any(row => row.GetProperty("caseId").GetGuid() == caseId
                                && row.GetProperty("status").GetString() == "Cleared");
            },
            "onaylanan serbest birakma kayda yansimadi");
    }
}
