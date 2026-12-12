using System.Net;
using BankOps.IntegrationTests.Infrastructure;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Primitives;

namespace BankOps.IntegrationTests;

/// <summary>
/// P0.2 — Approval ile Ledger arasindaki sira.
/// <para>
/// Kritik iddia: <b>oksuz onay talebi olusamaz</b>. Onay talebi artik blokeden SONRA ve
/// blokeyle AYNI transaction'da (outbox uzerinden) dogar; bloke kurulamazsa talep de dogmaz.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class ApprovalSagaTests(BankOpsApiFactory factory)
{
    private readonly OutboxProbe _outbox = new(factory);

    /// <summary>Ledger'in urettigi deterministik onay talebi kimligi (ApprovalService ile ayni formul).</summary>
    private static Guid ExpectedApprovalRequestId(string requestId) =>
        DeterministicGuid.From(
            "approval.request", $"{ApprovalRequestTypes.HighValueTransfer}:{requestId}");

    [Fact]
    public async Task Esik_ustu_transfer_bloke_ve_onay_talebini_birlikte_uretir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        // Bloke ANINDA gorunur (senkron, ayni transaction).
        (await TransferScenario.HeldAmountAsync(teller, transfer.SourceAccountId))
            .Should().Be(transfer.SourceHeldBefore + transfer.Amount);

        // Defter bakiyesi degismemistir: para henuz hareket etmedi.
        (await TransferScenario.BalanceAsync(teller, transfer.SourceAccountId))
            .Should().Be(transfer.SourceBalanceBefore);

        // Onay talebi outbox uzerinden gelir ve kimligi cagri aninda donenle AYNIDIR.
        (await TransferScenario.IsPendingAsync(manager, transfer.ApprovalRequestId)).Should().BeTrue();

        // Testler ayni demo hesaplarini paylasir: blokeyi asili birakma.
        await TransferScenario.ApproveAndSettleAsync(manager, teller, transfer);
    }

    /// <summary>
    /// Eski tasarimda once onay talebi yazilir, sonra bloke denenirdi; bloke basarisiz olursa
    /// telafi edici iptal calisirdi ("en iyi caba"). Yeni sirada telafiye gerek yoktur:
    /// bloke kurulamazsa hicbir sey commit edilmez.
    /// </summary>
    [Fact]
    public async Task Bloke_kurulamazsa_oksuz_onay_talebi_olusmaz()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var (source, target) = await TransferScenario.CustomerAccountsAsync(teller);
        var available = await TransferScenario.BalanceAsync(teller, source)
                        - await TransferScenario.HeldAmountAsync(teller, source);

        // Esigin (50.000) UZERINDE ama kullanilabilir bakiyenin de uzerinde bir tutar:
        // esik kontrolu gecer, bloke kontrolu patlar.
        var amount = available + 100_000m;
        var requestId = $"saga-orphan-{Guid.NewGuid()}";

        var response = await teller.PostRawAsync("/ledger/transactions/transfer", new
        {
            requestId,
            fromAccountId = source,
            toAccountId = target,
            amount,
            currency = "TRY",
            reference = "Yetersiz bakiyeli eşik üstü transfer"
        });

        response.StatusCode.Should().Be(HttpStatusCode.UnprocessableEntity);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("ledger.insufficient_funds");

        var orphanId = ExpectedApprovalRequestId(requestId);

        // Outbox'a hicbir sey yazilmamis olmali: basarisiz istekten dogan olaylar atilir.
        await _outbox.WaitUntilDrainedAsync();

        (await _outbox.ForEventTypeAsync(typeof(ApprovalRequestedIntegrationEvent)))
            .Should().NotContain(message => message.Payload.Contains(orphanId.ToString()),
                "bloke kurulamadığında onay talebi de yazılmamalıdır.");

        (await TransferScenario.IsPendingAsync(manager, orphanId))
            .Should().BeFalse("öksüz bir onay talebi karar kuyruğuna düşmemelidir.");
    }

    /// <summary>
    /// Talebi olusturan kullanici onu geri cekebilir; bloke edilen fon serbest kalir.
    /// Bu, telafi edici iptalin yerini alan ACIK ve kullanici tarafindan tetiklenen yoldur.
    /// </summary>
    [Fact]
    public async Task Maker_kendi_talebini_geri_cekince_bloke_serbest_kalir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        await teller.PostAsync(
            $"/approvals/{transfer.ApprovalRequestId}/withdraw",
            new { comment = "Yanlış hesap seçtim" });

        await Eventually.TrueAsync(
            async () => await TransferScenario.HeldAmountAsync(teller, transfer.SourceAccountId)
                        == transfer.SourceHeldBefore,
            "geri çekilen talebin blokesi serbest bırakılmadı");

        (await TransferScenario.BalanceAsync(teller, transfer.SourceAccountId))
            .Should().Be(transfer.SourceBalanceBefore, "geri çekme para hareketi ÜRETMEZ.");

        (await TransferScenario.IsPendingAsync(manager, transfer.ApprovalRequestId))
            .Should().BeFalse("geri çekilen talep karar kuyruğunda kalmamalıdır.");
    }

    [Fact]
    public async Task Baskasinin_talebi_geri_cekilemez()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var manager = await BankOpsClient.SignInAsync(factory, DemoUsers.ManagerKadikoy);

        var transfer = await TransferScenario.HoldForApprovalAsync(teller, manager);

        var response = await manager.PostRawAsync(
            $"/approvals/{transfer.ApprovalRequestId}/withdraw",
            new { comment = "ben düşüreyim" });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await BankOpsClient.ReadErrorCodeAsync(response)).Should().Be("approval.withdraw_not_maker");

        // Talep hala kuyrukta ve bloke duruyor.
        (await TransferScenario.IsPendingAsync(manager, transfer.ApprovalRequestId)).Should().BeTrue();
        (await TransferScenario.HeldAmountAsync(teller, transfer.SourceAccountId))
            .Should().Be(transfer.SourceHeldBefore + transfer.Amount);

        // Testi temiz birak: talebi maker geri ceksin.
        await teller.PostAsync(
            $"/approvals/{transfer.ApprovalRequestId}/withdraw", new { comment = "temizlik" });

        await Eventually.TrueAsync(
            async () => await TransferScenario.HeldAmountAsync(teller, transfer.SourceAccountId)
                        == transfer.SourceHeldBefore,
            "temizlik: bloke serbest bırakılmadı");
    }
}
