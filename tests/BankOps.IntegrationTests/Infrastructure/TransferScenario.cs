using System.Text.Json;

namespace BankOps.IntegrationTests.Infrastructure;

/// <summary>Eşik ustu transfer + maker-checker zincirini kuran ortak senaryo yardimcisi.</summary>
/// <summary>
/// Senaryo oncesi durumu da tasir: testler ayni demo hesaplarini paylastigi icin
/// mutlak degil <b>delta</b> uzerinden dogrulama yapilmalidir.
/// </summary>
public sealed record ThresholdTransfer(
    Guid TransactionId,
    Guid ApprovalRequestId,
    Guid SourceAccountId,
    Guid TargetAccountId,
    decimal Amount,
    decimal SourceBalanceBefore,
    decimal SourceHeldBefore,
    decimal TargetBalanceBefore);

public static class TransferScenario
{
    /// <summary>Kadikoy subesindeki iki musteri hesabini doner (GL hesaplari haric).</summary>
    public static async Task<(Guid Source, Guid Target)> CustomerAccountsAsync(BankOpsClient teller)
    {
        var accounts = await teller.GetAsync("/ledger/accounts");

        // API null alanlari hic yazmaz (WhenWritingNull), bu yuzden musteri hesaplarinda
        // 'glCode' anahtari BULUNMAZ — varligina degil yoklugana bakmak gerekir.
        var customerAccounts = accounts.EnumerateArray()
            .Where(a => !a.TryGetProperty("glCode", out var glCode) || glCode.ValueKind == JsonValueKind.Null)
            .Select(a => a.GetProperty("accountId").GetGuid())
            .ToList();

        customerAccounts.Should().HaveCountGreaterThanOrEqualTo(2, "demo seed en az iki müşteri hesabı oluşturur.");

        return (customerAccounts[0], customerAccounts[1]);
    }

    /// <summary>
    /// Taze, sifir bakiyeli bir musteri hesabi acar. Paylasilan demo hesaplarinin aksine
    /// baska HICBIR testin dokunmadigi bir hesaptir — hareket SAYISI ya da SIRASI uzerinden
    /// kesin iddialar (ornegin sayfalama) ancak boyle bir izolasyonla guvenilir olur;
    /// paylasilan hesapta ayni anda onlarca baska testin urettigi gurultu bu tur kesin
    /// sayimlari flaky yapardi.
    /// </summary>
    public static async Task<Guid> OpenFreshAccountAsync(BankOpsClient teller, string ownerName = "Test Hesabı")
    {
        var response = await teller.PostAsync("/ledger/accounts", new
        {
            ownerName,
            kind = "CustomerCurrent",
            currency = "TRY",
            annualInterestRatePercent = 0m
        });

        return response.GetProperty("accountId").GetGuid();
    }

    public static async Task<decimal> BalanceAsync(BankOpsClient client, Guid accountId)
    {
        var account = await client.GetAsync($"/ledger/accounts/{accountId}");
        return account.GetProperty("balance").GetDecimal();
    }

    public static async Task<decimal> HeldAmountAsync(BankOpsClient client, Guid accountId)
    {
        var account = await client.GetAsync($"/ledger/accounts/{accountId}");
        return account.GetProperty("heldAmount").GetDecimal();
    }

    /// <summary>Fonu hazirlar, esik ustu transferi baslatir ve onay kuyrugundaki talebi bulur.</summary>
    public static async Task<ThresholdTransfer> HoldForApprovalAsync(
        BankOpsClient teller,
        BankOpsClient manager,
        decimal amount = 75_000m)
    {
        var (source, target) = await CustomerAccountsAsync(teller);

        // Transferin fonu her kosulda yetsin.
        await teller.PostAsync("/ledger/transactions/deposit", new
        {
            requestId = $"scenario-fund-{Guid.NewGuid()}",
            accountId = source,
            amount = amount * 2,
            currency = "TRY",
            reference = "Senaryo fonlaması"
        });

        var sourceBalanceBefore = await BalanceAsync(teller, source);
        var sourceHeldBefore = await HeldAmountAsync(teller, source);
        var targetBalanceBefore = await BalanceAsync(teller, target);

        var transfer = await teller.PostAsync("/ledger/transactions/transfer", new
        {
            requestId = $"scenario-transfer-{Guid.NewGuid()}",
            fromAccountId = source,
            toAccountId = target,
            amount,
            currency = "TRY",
            reference = "Senaryo havalesi"
        });

        transfer.GetProperty("outcome").GetString().Should().Be("PendingApproval");

        var transactionId = transfer.GetProperty("transactionId").GetGuid();
        var approvalRequestId = transfer.GetProperty("approvalRequestId").GetGuid();

        // Talep, blokeyle ayni transaction'da outbox'a yazilir; kuyruga kisa sure sonra duser.
        await WaitUntilPendingAsync(manager, approvalRequestId);

        return new ThresholdTransfer(
            transactionId, approvalRequestId, source, target, amount,
            sourceBalanceBefore, sourceHeldBefore, targetBalanceBefore);
    }

    public static Task WaitUntilPendingAsync(BankOpsClient checker, Guid approvalRequestId) =>
        Eventually.TrueAsync(
            async () => await IsPendingAsync(checker, approvalRequestId),
            $"onay talebi {approvalRequestId} karar kuyruğuna düşmedi");

    public static async Task<bool> IsPendingAsync(BankOpsClient checker, Guid approvalRequestId)
    {
        var pending = await checker.GetAsync("/approvals/pending");

        return pending.EnumerateArray()
            .Any(request => request.GetProperty("approvalRequestId").GetGuid() == approvalRequestId);
    }

    /// <summary>Onaylar ve defter tarafinin (outbox uzerinden) tamamlanmasini bekler.</summary>
    public static async Task ApproveAndSettleAsync(
        BankOpsClient manager,
        BankOpsClient reader,
        ThresholdTransfer transfer)
    {
        await manager.PostAsync($"/approvals/{transfer.ApprovalRequestId}/approve", new { comment = "Uygundur" });

        await Eventually.TrueAsync(
            async () => await HeldAmountAsync(reader, transfer.SourceAccountId) == transfer.SourceHeldBefore
                        && await BalanceAsync(reader, transfer.SourceAccountId)
                           == transfer.SourceBalanceBefore - transfer.Amount,
            "onay sonrası transfer defterde işlenmedi");
    }
}
