using System.Net;
using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// P1.1 — hesap kapatma onay akisi.
/// <para>
/// <c>ApprovalRequestTypes.AccountClosure</c> onceden sozlesmede ilan edilmis ama ne
/// seed'lenmis bir kurali ne de bir tuketicisi vardi. Bu testler akisin gercekten
/// bagli oldugunu dogrular.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class AccountClosureTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Hesap_kapatma_mudur_onayindan_sonra_gerceklesir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var opened = await teller.PostAsync("/ledger/accounts", new
        {
            ownerName = "Kapatilacak Hesap",
            kind = "CustomerCurrent",
            currency = "TRY",
            annualInterestRatePercent = 0m
        });

        var accountId = opened.GetProperty("accountId").GetGuid();

        var closure = await teller.PostAsync($"/ledger/accounts/{accountId}/close", new
        {
            requestId = $"closure-{Guid.NewGuid()}",
            reason = "Musteri talebi"
        });

        var approvalRequestId = closure.GetProperty("approvalRequestId").GetGuid();
        closure.GetProperty("requiredApproverRole").GetString().Should().Be("BranchManager");

        // Onaydan ONCE hesap hala aktif: kapatma tek kisilik bir karar degildir.
        var beforeApproval = await teller.GetAsync($"/ledger/accounts/{accountId}");
        beforeApproval.GetProperty("status").GetString().Should().Be("Active");

        await TransferScenario.WaitUntilPendingAsync(manager, approvalRequestId);
        await manager.PostAsync($"/approvals/{approvalRequestId}/approve", new { comment = "Uygundur" });

        await Eventually.TrueAsync(
            async () =>
            {
                var account = await teller.GetAsync($"/ledger/accounts/{accountId}");
                return account.GetProperty("status").GetString() == "Closed";
            },
            "onaylanan kapatma deftere islenmedi");
    }

    [Fact]
    public async Task Bakiyesi_olan_hesap_kapatma_talebi_bile_olusturamaz()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        var opened = await teller.PostAsync("/ledger/accounts", new
        {
            ownerName = "Bakiyeli Hesap",
            kind = "CustomerCurrent",
            currency = "TRY",
            annualInterestRatePercent = 0m
        });

        var accountId = opened.GetProperty("accountId").GetGuid();

        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"closure-balance-{Guid.NewGuid()}",
            accountId,
            amount = 500m,
            currency = "TRY",
            reference = "Kapatma engeli testi"
        });

        var response = await teller.PostRawAsync($"/ledger/accounts/{accountId}/close", new
        {
            requestId = $"closure-blocked-{Guid.NewGuid()}",
            reason = "Kapatilsin"
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("ledger.account.non_zero_balance");
    }

    /// <summary>
    /// Talep ile karar arasinda hesaba para girerse kapatma UYGULANMAZ:
    /// kural onay aninda yeniden calisir.
    /// </summary>
    [Fact]
    public async Task Talep_ile_karar_arasinda_para_girerse_kapatma_uygulanmaz()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var opened = await teller.PostAsync("/ledger/accounts", new
        {
            ownerName = "Son Anda Para Giren Hesap",
            kind = "CustomerCurrent",
            currency = "TRY",
            annualInterestRatePercent = 0m
        });

        var accountId = opened.GetProperty("accountId").GetGuid();

        var closure = await teller.PostAsync($"/ledger/accounts/{accountId}/close", new
        {
            requestId = $"closure-race-{Guid.NewGuid()}",
            reason = "Musteri talebi"
        });

        var approvalRequestId = closure.GetProperty("approvalRequestId").GetGuid();

        // Onay beklerken hesaba para girer.
        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"closure-race-deposit-{Guid.NewGuid()}",
            accountId,
            amount = 750m,
            currency = "TRY",
            reference = "Son anda gelen para"
        });

        await TransferScenario.WaitUntilPendingAsync(manager, approvalRequestId);
        await manager.PostAsync($"/approvals/{approvalRequestId}/approve", new { comment = "Uygundur" });

        // Onay verildi ama defter kurali kapatmayi reddeder; hesap ACIK kalir.
        await Task.Delay(TimeSpan.FromSeconds(2));

        var account = await teller.GetAsync($"/ledger/accounts/{accountId}");
        account.GetProperty("status").GetString()
            .Should().Be("Active", "bakiyesi sifir olmayan hesap onay verilmis olsa bile kapatilamaz.");
    }
}
