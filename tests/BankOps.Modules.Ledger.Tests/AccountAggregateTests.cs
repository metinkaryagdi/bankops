using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Tests;

public sealed class AccountAggregateTests
{
    private static readonly DateTimeOffset Now = TestAccounts.Now;

    [Fact]
    public void Para_yatirinca_bakiye_artar()
    {
        var account = TestAccounts.Customer(openingBalance: 1_000m);
        var cash = TestAccounts.BranchCash();

        var deposited = account.Deposit(Guid.NewGuid(), "req-1", 250m, "TRY", cash.Ref, "Nakit", TestAccounts.TellerId, Now);

        deposited.IsSuccess.Should().BeTrue();
        account.Evolve(deposited.Value);

        account.Balance.Should().Be(1_250m);
        account.AvailableBalance.Should().Be(1_250m);
    }

    [Fact]
    public void Kullanilabilir_bakiyeden_fazlasi_cekilemez()
    {
        var account = TestAccounts.Customer(openingBalance: 500m);
        var cash = TestAccounts.BranchCash();

        var result = account.Withdraw(Guid.NewGuid(), "req-2", 500.01m, "TRY", cash.Ref, "Nakit", TestAccounts.TellerId, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.insufficient_funds");
        account.Balance.Should().Be(500m, "basarisiz komut durumu degistirmemelidir.");
    }

    [Fact]
    public void Bloke_tutar_defter_bakiyesini_degistirmez_ama_kullanilabiliri_dusurur()
    {
        var account = TestAccounts.Customer(openingBalance: 100_000m);
        var destination = TestAccounts.Customer(accountNumber: "TR1000000000002");

        var held = account.HoldForApproval(
            Guid.NewGuid(), "req-3", Guid.NewGuid(), destination.Ref, 60_000m, "TRY", "Havale", TestAccounts.TellerId, Now);

        held.IsSuccess.Should().BeTrue();
        account.Evolve(held.Value);

        account.Balance.Should().Be(100_000m, "onay bekleyen transfer henuz gerceklesmedi.");
        account.HeldAmount.Should().Be(60_000m);
        account.AvailableBalance.Should().Be(40_000m);
    }

    [Fact]
    public void Bloke_varken_kullanilabilir_bakiyenin_ustunde_ikinci_islem_yapilamaz()
    {
        var account = TestAccounts.Customer(openingBalance: 100_000m);
        var destination = TestAccounts.Customer(accountNumber: "TR1000000000002");
        var cash = TestAccounts.BranchCash();

        account.Evolve(account.HoldForApproval(
            Guid.NewGuid(), "req-4", Guid.NewGuid(), destination.Ref, 60_000m, "TRY", "Havale", TestAccounts.TellerId, Now).Value);

        var result = account.Withdraw(Guid.NewGuid(), "req-5", 50_000m, "TRY", cash.Ref, "Nakit", TestAccounts.TellerId, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.insufficient_funds");
        result.Error.Message.Should().Contain("bloke");
    }

    [Fact]
    public void Onay_verilince_bloke_tutar_transfere_donusur()
    {
        var account = TestAccounts.Customer(openingBalance: 100_000m);
        var destination = TestAccounts.Customer(accountNumber: "TR1000000000002");
        var transactionId = Guid.NewGuid();

        account.Evolve(account.HoldForApproval(
            transactionId, "req-6", Guid.NewGuid(), destination.Ref, 60_000m, "TRY", "Havale", TestAccounts.TellerId, Now).Value);

        var released = account.ReleaseHeldTransfer(
            transactionId, "req-6", destination.Ref, 60_000m, "Havale", TestAccounts.TellerId, Now);

        released.IsSuccess.Should().BeTrue();
        account.Evolve(released.Value);

        account.Balance.Should().Be(40_000m);
        account.HeldAmount.Should().Be(0m);
        account.AvailableBalance.Should().Be(40_000m);
    }

    [Fact]
    public void Onay_reddedilince_bloke_serbest_kalir_ve_bakiye_hic_degismemis_olur()
    {
        var account = TestAccounts.Customer(openingBalance: 100_000m);
        var destination = TestAccounts.Customer(accountNumber: "TR1000000000002");
        var transactionId = Guid.NewGuid();
        var approvalId = Guid.NewGuid();

        account.Evolve(account.HoldForApproval(
            transactionId, "req-7", approvalId, destination.Ref, 60_000m, "TRY", "Havale", TestAccounts.TellerId, Now).Value);

        var rejected = account.RejectHeldTransfer(
            transactionId, approvalId, 60_000m, "Mudur reddetti", TestAccounts.TellerId, Now);

        rejected.IsSuccess.Should().BeTrue();
        account.Evolve(rejected.Value);

        account.Balance.Should().Be(100_000m);
        account.HeldAmount.Should().Be(0m);
    }

    [Fact]
    public void Bloke_hesapta_islem_yapilamaz()
    {
        var account = TestAccounts.Customer(openingBalance: 5_000m);
        var cash = TestAccounts.BranchCash();

        account.Evolve(account.Freeze("AML incelemesi", TestAccounts.TellerId, "Compliance", Now).Value);

        account.Status.Should().Be(AccountStatus.Frozen);

        account.Deposit(Guid.NewGuid(), "r", 100m, "TRY", cash.Ref, "x", TestAccounts.TellerId, Now)
            .Error.Code.Should().Be("ledger.account.frozen");

        account.Withdraw(Guid.NewGuid(), "r", 100m, "TRY", cash.Ref, "x", TestAccounts.TellerId, Now)
            .Error.Code.Should().Be("ledger.account.frozen");
    }

    [Fact]
    public void Blokesi_kaldirilan_hesap_tekrar_islem_yapabilir()
    {
        var account = TestAccounts.Customer(openingBalance: 5_000m);
        var cash = TestAccounts.BranchCash();

        account.Evolve(account.Freeze("AML", TestAccounts.TellerId, "Compliance", Now).Value);
        account.Evolve(account.Unfreeze("Inceleme temiz cikti", TestAccounts.TellerId, Now).Value);

        account.Status.Should().Be(AccountStatus.Active);
        account.Deposit(Guid.NewGuid(), "r", 100m, "TRY", cash.Ref, "x", TestAccounts.TellerId, Now)
            .IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Bakiyesi_olan_hesap_kapatilamaz()
    {
        var account = TestAccounts.Customer(openingBalance: 1m);

        var result = account.Close("Musteri talebi", TestAccounts.TellerId, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.account.non_zero_balance");
    }

    [Fact]
    public void Farkli_para_biriminde_islem_reddedilir()
    {
        var account = TestAccounts.Customer(openingBalance: 1_000m, currency: "TRY");
        var cash = TestAccounts.BranchCash();

        var result = account.Deposit(Guid.NewGuid(), "r", 100m, "USD", cash.Ref, "x", TestAccounts.TellerId, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.currency_mismatch");
    }

    [Fact]
    public void GL_hesabinda_dogrudan_musteri_islemi_yapilamaz()
    {
        var cash = TestAccounts.BranchCash();
        var customer = TestAccounts.Customer();

        var result = cash.Deposit(Guid.NewGuid(), "r", 100m, "TRY", customer.Ref, "x", TestAccounts.TellerId, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.gl.direct_operation_denied");
    }

    [Fact]
    public void Musteri_hesabina_GL_bacagi_yazilamaz()
    {
        var customer = TestAccounts.Customer();
        var cash = TestAccounts.BranchCash();

        var result = customer.PostGeneralLedgerLeg(
            Guid.NewGuid(), "r", PostingDirection.Debit, 100m, "TRY", "x", cash.Ref, TestAccounts.TellerId, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.gl.not_a_gl_account");
    }

    [Fact]
    public void Aktif_hesap_hem_kaynak_hem_hedef_olamaz()
    {
        var account = TestAccounts.Customer(openingBalance: 1_000m);

        var result = account.InitiateTransfer(
            Guid.NewGuid(), "r", account.Ref, 100m, "TRY", "x", TestAccounts.TellerId, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.transfer.same_account");
    }

    [Fact]
    public void Sube_kasasi_borc_kaydiyla_artar_alacak_kaydiyla_azalir()
    {
        var cash = TestAccounts.BranchCash();
        var customer = TestAccounts.Customer();

        cash.Evolve(cash.PostGeneralLedgerLeg(
            Guid.NewGuid(), "r1", PostingDirection.Debit, 1_000m, "TRY", "Yatirma", customer.Ref, TestAccounts.TellerId, Now).Value);

        cash.Balance.Should().Be(1_000m, "kasa bir AKTIF hesaptir: borc kaydi bakiyeyi artirir.");

        cash.Evolve(cash.PostGeneralLedgerLeg(
            Guid.NewGuid(), "r2", PostingDirection.Credit, 400m, "TRY", "Cekme", customer.Ref, TestAccounts.TellerId, Now).Value);

        cash.Balance.Should().Be(600m);
    }

    [Fact]
    public void Musteri_hesabi_alacak_kaydiyla_artar_borc_kaydiyla_azalir()
    {
        var account = TestAccounts.Customer(openingBalance: 1_000m);
        var cash = TestAccounts.BranchCash();

        account.Kind.NaturalBalanceDirection().Should().Be(PostingDirection.Credit,
            "musteri mevduati banka acisindan bir YUKUMLULUKTUR.");

        account.Evolve(account.Withdraw(
            Guid.NewGuid(), "r", 400m, "TRY", cash.Ref, "Cekme", TestAccounts.TellerId, Now).Value);

        account.Balance.Should().Be(600m);
    }
}
