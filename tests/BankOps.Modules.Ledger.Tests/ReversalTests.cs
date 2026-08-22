using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Events;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Tests;

/// <summary>
/// TERS KAYIT (reversal). Event sourcing'de gecmis SILINMEZ: hatali bir islem, etkisini
/// notrleyen yeni bir kayitla duzeltilir. Bu testler iki seyi birlikte dogrular:
/// (a) bakiye orijinal islem oncesine doner, (b) cift tarafli kayit dengesi korunur.
/// </summary>
public sealed class ReversalTests
{
    private static readonly Guid Checker = Guid.Parse("a1000000-0000-0000-0000-0000000000cc");
    private static readonly Guid ApprovalRequestId = Guid.Parse("e2000000-0000-0000-0000-000000000001");

    [Fact]
    public void Ters_kayit_sonrasi_bakiye_orijinal_islem_oncesine_doner()
    {
        var account = TestAccounts.Customer(openingBalance: 10_000m);
        var cash = TestAccounts.BranchCash();
        var balanceBefore = account.Balance;

        var depositTransactionId = Guid.NewGuid();
        var deposited = account.Deposit(
            depositTransactionId, "req-1", 2_500m, "TRY", cash.Ref, "Yanlis giris", TestAccounts.TellerId, TestAccounts.Now);

        account.Evolve(deposited.Value);
        account.Balance.Should().Be(balanceBefore + 2_500m);

        var reversed = account.ReverseMovement(
            Guid.NewGuid(), "req-1-rev", depositTransactionId, "Hatali tutar girildi",
            ApprovalRequestId, Checker, TestAccounts.Now);

        reversed.IsSuccess.Should().BeTrue(reversed.IsFailure ? reversed.Error.Message : string.Empty);
        reversed.Value.Amount.Should().Be(2_500m, "tutar cagirandan degil aggregate'in gecmisinden okunur.");
        reversed.Value.Side.Should().Be(PostingSide.Debit, "bir alacagin tersi borctur.");

        account.Evolve(reversed.Value);
        account.Balance.Should().Be(balanceBefore, "ters kayit orijinal islemin etkisini tam olarak notrler.");
    }

    [Fact]
    public void Cekme_isleminin_ters_kaydi_parayi_geri_yukler()
    {
        var account = TestAccounts.Customer(openingBalance: 10_000m);
        var cash = TestAccounts.BranchCash();
        var balanceBefore = account.Balance;

        var withdrawalId = Guid.NewGuid();
        var withdrawn = account.Withdraw(
            withdrawalId, "req-2", 4_000m, "TRY", cash.Ref, "Yanlis cekme", TestAccounts.TellerId, TestAccounts.Now);

        account.Evolve(withdrawn.Value);
        account.Balance.Should().Be(balanceBefore - 4_000m);

        var reversed = account.ReverseMovement(
            Guid.NewGuid(), "req-2-rev", withdrawalId, "Musteri talebi disi cekme",
            ApprovalRequestId, Checker, TestAccounts.Now);

        reversed.Value.Side.Should().Be(PostingSide.Credit, "bir borcun tersi alacaktir.");

        account.Evolve(reversed.Value);
        account.Balance.Should().Be(balanceBefore);
    }

    [Fact]
    public void Ayni_islem_iki_kez_ters_kaydedilemez()
    {
        var account = TestAccounts.Customer(openingBalance: 10_000m);
        var cash = TestAccounts.BranchCash();

        var transactionId = Guid.NewGuid();
        var deposited = account.Deposit(
            transactionId, "req-3", 1_000m, "TRY", cash.Ref, "Giris", TestAccounts.TellerId, TestAccounts.Now);
        account.Evolve(deposited.Value);

        var first = account.ReverseMovement(
            Guid.NewGuid(), "req-3-rev", transactionId, "Duzeltme", ApprovalRequestId, Checker, TestAccounts.Now);
        first.IsSuccess.Should().BeTrue();
        account.Evolve(first.Value);

        var second = account.ReverseMovement(
            Guid.NewGuid(), "req-3-rev-2", transactionId, "Tekrar duzeltme", ApprovalRequestId, Checker, TestAccounts.Now);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("ledger.reversal.already_reversed");
    }

    [Fact]
    public void Baska_hesabin_islemi_ters_kaydedilemez()
    {
        var account = TestAccounts.Customer(openingBalance: 5_000m);

        var result = account.ReverseMovement(
            Guid.NewGuid(), "req-4", Guid.NewGuid(), "Baska hesabin islemi",
            ApprovalRequestId, Checker, TestAccounts.Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.reversal.transaction_not_on_account");
    }

    [Fact]
    public void Kapali_hesapta_ters_kayit_yapilamaz()
    {
        var account = TestAccounts.Customer(openingBalance: 3_000m);
        var cash = TestAccounts.BranchCash();

        var transactionId = Guid.NewGuid();
        var withdrawn = account.Withdraw(
            transactionId, "req-5", 3_000m, "TRY", cash.Ref, "Bakiye sifirlandi", TestAccounts.TellerId, TestAccounts.Now);
        account.Evolve(withdrawn.Value);

        var closed = account.Close("Musteri talebi", TestAccounts.TellerId, TestAccounts.Now);
        closed.IsSuccess.Should().BeTrue(closed.IsFailure ? closed.Error.Message : string.Empty);
        account.Evolve(closed.Value);

        var result = account.ReverseMovement(
            Guid.NewGuid(), "req-5-rev", transactionId, "Gec kalan duzeltme",
            ApprovalRequestId, Checker, TestAccounts.Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.account.closed");
    }

    [Fact]
    public void Karsiligi_kalmamis_alacagin_ters_kaydi_reddedilir()
    {
        var account = TestAccounts.Customer();
        var cash = TestAccounts.BranchCash();

        // Yanlislikla 5.000 yatirildi, sonra musteri parayi cekti.
        var depositId = Guid.NewGuid();
        var deposited = account.Deposit(
            depositId, "req-6", 5_000m, "TRY", cash.Ref, "Hatali yatirma", TestAccounts.TellerId, TestAccounts.Now);
        account.Evolve(deposited.Value);

        var withdrawn = account.Withdraw(
            Guid.NewGuid(), "req-6b", 5_000m, "TRY", cash.Ref, "Musteri cekti", TestAccounts.TellerId, TestAccounts.Now);
        account.Evolve(withdrawn.Value);

        var result = account.ReverseMovement(
            Guid.NewGuid(), "req-6-rev", depositId, "Hatali yatirmanin geri alinmasi",
            ApprovalRequestId, Checker, TestAccounts.Now);

        result.IsFailure.Should().BeTrue("cikis yonlu ters kaydin da karsiligi olmalidir.");
        result.Error.Code.Should().Be("ledger.insufficient_funds");
    }

    [Fact]
    public void Ters_kayit_gerekcesi_zorunludur()
    {
        var account = TestAccounts.Customer(openingBalance: 1_000m);
        var cash = TestAccounts.BranchCash();

        var transactionId = Guid.NewGuid();
        var deposited = account.Deposit(
            transactionId, "req-7", 500m, "TRY", cash.Ref, "Giris", TestAccounts.TellerId, TestAccounts.Now);
        account.Evolve(deposited.Value);

        var result = account.ReverseMovement(
            Guid.NewGuid(), "req-7-rev", transactionId, "   ", ApprovalRequestId, Checker, TestAccounts.Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.reversal.reason_required");
    }

    // ------------------------------------------------------------------ Cift tarafli kayit

    [Fact]
    public void Ters_yevmiye_kaydi_orijinalin_tam_aynasidir_ve_dengelidir()
    {
        var customer = new AccountRef(Guid.NewGuid(), "TR1000000000001");
        var cash = new AccountRef(Guid.NewGuid(), "GL-CASH");
        var originalId = Guid.NewGuid();

        var original = DoubleEntryBookkeeper.ForDeposit(
            originalId, customer, cash, 7_500m, "TRY", "Hatali yatirma", TestAccounts.Now);

        var reversal = DoubleEntryBookkeeper.ForReversal(
            Guid.NewGuid(), original.Value.Postings, "Ters kayit", TestAccounts.Now);

        reversal.IsSuccess.Should().BeTrue(reversal.IsFailure ? reversal.Error.Message : string.Empty);
        reversal.Value.IsBalanced.Should().BeTrue("ters kayit da JournalEntry.Create'ten gecer.");
        reversal.Value.TotalDebits.Should().Be(original.Value.TotalCredits);
        reversal.Value.TotalCredits.Should().Be(original.Value.TotalDebits);

        // Her bacak ters yonde, ayni tutarda.
        foreach (var originalPosting in original.Value.Postings)
        {
            var mirrored = reversal.Value.Postings.Single(p => p.AccountId == originalPosting.AccountId);

            mirrored.Amount.Should().Be(originalPosting.Amount);
            mirrored.Direction.Should().NotBe(originalPosting.Direction);
        }

        // Ikisinin isaretli toplami sifir: defter uzerindeki net etki yok.
        (original.Value.SignedSum + reversal.Value.SignedSum).Should().Be(0m);
    }

    [Fact]
    public void Transferin_ters_kaydi_da_dengede_kalir()
    {
        var from = new AccountRef(Guid.NewGuid(), "TR1000000000001");
        var to = new AccountRef(Guid.NewGuid(), "TR1000000000002");

        var original = DoubleEntryBookkeeper.ForTransfer(
            Guid.NewGuid(), from, to, 12_345.67m, "TRY", "Yanlis alici", TestAccounts.Now);

        var reversal = DoubleEntryBookkeeper.ForReversal(
            Guid.NewGuid(), original.Value.Postings, "Ters kayit", TestAccounts.Now);

        reversal.Value.IsBalanced.Should().BeTrue();
        reversal.Value.Postings.Single(p => p.AccountId == from.Id).Direction
            .Should().Be(PostingDirection.Credit, "kaynak hesap para iade alir.");
        reversal.Value.Postings.Single(p => p.AccountId == to.Id).Direction
            .Should().Be(PostingDirection.Debit, "hedef hesaptan para geri alinir.");
    }

    [Fact]
    public void Bacaksiz_ters_kayit_uretilemez()
    {
        var result = DoubleEntryBookkeeper.ForReversal(
            Guid.NewGuid(), [], "Ters kayit", TestAccounts.Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.reversal.no_original_postings");
    }

    [Fact]
    public void Genel_muhasebe_hesabi_ters_kaydin_musteri_bacagi_olamaz()
    {
        var cash = TestAccounts.BranchCash();

        var result = cash.ReverseMovement(
            Guid.NewGuid(), "req-8", Guid.NewGuid(), "Deneme", ApprovalRequestId, Checker, TestAccounts.Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.gl.direct_operation_denied");
    }
}
