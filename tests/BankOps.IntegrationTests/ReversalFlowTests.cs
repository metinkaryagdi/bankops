using System.Net;
using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// P0.5 — ters kayit akisi ucdan uca: hatali islem -> onay -> defterde duzeltme.
/// <para>
/// Kayit hicbir noktada SILINMEZ; ekstrede hem hatali islem hem duzeltmesi durur.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class ReversalFlowTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Hatali_yatirma_onay_sonrasi_ters_kayitla_notrlenir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        // Taze hesap: paylasilan demo hesabinda onlarca baska testin de urettigi trafik
        // ekstre satir sayimini gurultulu kilardi.
        var accountId = await TransferScenario.OpenFreshAccountAsync(teller);
        var balanceBefore = await TransferScenario.BalanceAsync(teller, accountId);

        // 1) Hatali para yatirma.
        var deposit = await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"reversal-deposit-{Guid.NewGuid()}",
            accountId,
            amount = 3_000m,
            currency = "TRY",
            reference = "Yanlis tutar girildi"
        });

        var transactionId = deposit.GetProperty("transactionId").GetGuid();
        (await TransferScenario.BalanceAsync(teller, accountId)).Should().Be(balanceBefore + 3_000m);

        // 2) Ters kayit talebi — tutar ne olursa olsun ONAYA duser.
        var reversal = await teller.PostAsync($"/ledger/transactions/{transactionId}/reverse", new
        {
            requestId = $"reversal-{Guid.NewGuid()}",
            reason = "Gise hatasi: tutar yanlis girildi"
        });

        var approvalRequestId = reversal.GetProperty("approvalRequestId").GetGuid();
        reversal.GetProperty("amount").GetDecimal().Should().Be(3_000m);
        reversal.GetProperty("requiredApproverRole").GetString().Should().Be("BranchManager");

        // Onay gelmeden defter DEGISMEZ (ters kayit icin bloke de kurulmaz).
        (await TransferScenario.BalanceAsync(teller, accountId)).Should().Be(balanceBefore + 3_000m);
        (await TransferScenario.HeldAmountAsync(teller, accountId)).Should().Be(0m);

        // 3) Mudur onaylar.
        await TransferScenario.WaitUntilPendingAsync(manager, approvalRequestId);
        await manager.PostAsync($"/approvals/{approvalRequestId}/approve", new { comment = "Gise hatasi dogrulandi" });

        await Eventually.TrueAsync(
            async () => await TransferScenario.BalanceAsync(teller, accountId) == balanceBefore,
            "onaylanan ters kayit deftere islenmedi");

        // 4) Ekstrede HEM hatali islem HEM duzeltmesi gorunur — hicbiri silinmez.
        var statement = await teller.GetAsync($"/ledger/accounts/{accountId}/statement?take=20");
        var rows = statement.GetProperty("lines").EnumerateArray().ToList();

        rows.Should().Contain(row => row.GetProperty("transactionId").GetGuid() == transactionId,
            "orijinal hatali kayit ekstrede kalir.");

        rows.Should().Contain(row => row.GetProperty("movementType").GetString() == "Reversal",
            "ters kayit ekstrede ayri bir satir olarak gorunur.");
    }

    [Fact]
    public async Task Ayni_islem_ikinci_kez_ters_kaydedilemez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var (accountId, _) = await TransferScenario.CustomerAccountsAsync(teller);
        var balanceBefore = await TransferScenario.BalanceAsync(teller, accountId);

        var deposit = await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"double-reversal-deposit-{Guid.NewGuid()}",
            accountId,
            amount = 1_200m,
            currency = "TRY",
            reference = "Ilk giris"
        });

        var transactionId = deposit.GetProperty("transactionId").GetGuid();

        var reversal = await teller.PostAsync($"/ledger/transactions/{transactionId}/reverse", new
        {
            requestId = $"double-reversal-{Guid.NewGuid()}",
            reason = "Ilk duzeltme"
        });

        var approvalRequestId = reversal.GetProperty("approvalRequestId").GetGuid();
        await TransferScenario.WaitUntilPendingAsync(manager, approvalRequestId);
        await manager.PostAsync($"/approvals/{approvalRequestId}/approve", new { comment = "Uygundur" });

        await Eventually.TrueAsync(
            async () => await TransferScenario.BalanceAsync(teller, accountId) == balanceBefore,
            "ilk ters kayit islenmedi");

        // Ikinci kez ters kayit denemesi reddedilmeli.
        var second = await teller.PostRawAsync($"/ledger/transactions/{transactionId}/reverse", new
        {
            requestId = $"double-reversal-again-{Guid.NewGuid()}",
            reason = "Ikinci duzeltme denemesi"
        });

        second.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await BankOpsClient.ReadErrorCodeAsync(second)).Should().Be("ledger.reversal.already_reversed");
    }

    [Fact]
    public async Task Var_olmayan_islem_ters_kaydedilemez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        var response = await teller.PostRawAsync($"/ledger/transactions/{Guid.NewGuid()}/reverse", new
        {
            requestId = $"missing-reversal-{Guid.NewGuid()}",
            reason = "Olmayan islem"
        });

        response.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("ledger.reversal.original_not_found");
    }
}
