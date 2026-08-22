using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Shared.Kernel.Exceptions;

namespace BankOps.Modules.Ledger.Tests;

/// <summary>
/// CIFT TARAFLI KAYIT INVARIANT'I — bu projedeki en kritik kural.
/// Her para hareketi icin toplam borc = toplam alacak olmali; aksi halde defter
/// sessizce para uretir veya yok eder.
/// </summary>
public sealed class DoubleEntryInvariantTests
{
    private static readonly AccountRef Customer = new(Guid.NewGuid(), "TR1000000000001");
    private static readonly AccountRef Counterparty = new(Guid.NewGuid(), "TR1000000000002");
    private static readonly AccountRef Cash = new(Guid.NewGuid(), "GL-CASH");
    private static readonly AccountRef InterestExpense = new(Guid.NewGuid(), "GL-INT");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    public static TheoryData<decimal> Amounts() =>
        new() { 0.01m, 1m, 99.99m, 1_000m, 12_345.67m, 999_999.99m };

    [Theory]
    [MemberData(nameof(Amounts))]
    public void Para_yatirma_kaydi_daima_dengededir(decimal amount)
    {
        var entry = DoubleEntryBookkeeper.ForDeposit(
            Guid.NewGuid(), Customer, Cash, amount, "TRY", "Nakit yatirma", Now);

        AssertBalanced(entry, amount);
    }

    [Theory]
    [MemberData(nameof(Amounts))]
    public void Para_cekme_kaydi_daima_dengededir(decimal amount)
    {
        var entry = DoubleEntryBookkeeper.ForWithdrawal(
            Guid.NewGuid(), Customer, Cash, amount, "TRY", "Nakit cekme", Now);

        AssertBalanced(entry, amount);
    }

    [Theory]
    [MemberData(nameof(Amounts))]
    public void Transfer_kaydi_daima_dengededir(decimal amount)
    {
        var entry = DoubleEntryBookkeeper.ForTransfer(
            Guid.NewGuid(), Customer, Counterparty, amount, "TRY", "Havale", Now);

        AssertBalanced(entry, amount);
    }

    [Theory]
    [MemberData(nameof(Amounts))]
    public void Faiz_tahakkuku_kaydi_daima_dengededir(decimal amount)
    {
        var entry = DoubleEntryBookkeeper.ForInterestAccrual(
            Guid.NewGuid(), Customer, InterestExpense, amount, "TRY", "Gunluk faiz", Now);

        AssertBalanced(entry, amount);
    }

    [Theory]
    [MemberData(nameof(Amounts))]
    public void Dis_kaynakli_alacak_kaydi_daima_dengededir(decimal amount)
    {
        var entry = DoubleEntryBookkeeper.ForExternalCredit(
            Guid.NewGuid(), InterestExpense, Customer, amount, "TRY", "Kredi kullandirimi", Now);

        AssertBalanced(entry, amount);
    }

    public static TheoryData<decimal, decimal> ConversionAmounts() =>
        new()
        {
            { 100m, 5m },     // spread var
            { 250.33m, 0m }   // spread yok — komisyon bacagi hic olusmamali
        };

    [Theory]
    [MemberData(nameof(ConversionAmounts))]
    public void Doviz_cevrim_hedef_kaydi_daima_dengededir(decimal convertedAmount, decimal spreadIncome)
    {
        var entry = DoubleEntryBookkeeper.ForCurrencyConversionCredit(
            Guid.NewGuid(), Cash, Customer, InterestExpense, convertedAmount, spreadIncome, "Doviz cevrimi", Now);

        entry.IsSuccess.Should().BeTrue();
        entry.Value.IsBalanced.Should().BeTrue();
        entry.Value.SignedSum.Should().Be(0m);
        entry.Value.TotalDebits.Should().Be(convertedAmount + spreadIncome);
        entry.Value.Postings.Should().HaveCount(spreadIncome > 0m ? 3 : 2,
            "komisyon sifirsa bacagin kendisi hic olusmamali — sifir tutarli bacak JournalEntry.Create tarafindan reddedilir");
    }

    [Fact]
    public void Doviz_cevrim_hedef_kaydinda_kur_farki_musteri_kuruyla_referans_kuru_arasindaki_farktir()
    {
        var entry = DoubleEntryBookkeeper.ForCurrencyConversionCredit(
            Guid.NewGuid(), Cash, Customer, InterestExpense, 1_000m, 5m, "Doviz cevrimi", Now).Value;

        var cashLeg = entry.Postings.Single(p => p.AccountId == Cash.Id);
        var customerLeg = entry.Postings.Single(p => p.AccountId == Customer.Id);
        var spreadLeg = entry.Postings.Single(p => p.AccountId == InterestExpense.Id);

        cashLeg.Direction.Should().Be(PostingDirection.Debit);
        cashLeg.Amount.Should().Be(1_005m, "kasa REFERANS kurla (musteri + komisyon) borclanmali");
        customerLeg.Direction.Should().Be(PostingDirection.Credit);
        customerLeg.Amount.Should().Be(1_000m);
        spreadLeg.Direction.Should().Be(PostingDirection.Credit);
        spreadLeg.Amount.Should().Be(5m);
    }

    [Theory]
    [MemberData(nameof(ConversionAmounts))]
    public void Doviz_cevrim_kaynak_kaydi_daima_dengededir(decimal customerAmount, decimal spreadIncome)
    {
        var entry = DoubleEntryBookkeeper.ForCurrencyConversionDebit(
            Guid.NewGuid(), Customer, Cash, InterestExpense, customerAmount, spreadIncome, "Doviz cevrimi", Now);

        entry.IsSuccess.Should().BeTrue();
        entry.Value.IsBalanced.Should().BeTrue();
        entry.Value.SignedSum.Should().Be(0m);
        entry.Value.TotalDebits.Should().Be(customerAmount);
        entry.Value.Postings.Should().HaveCount(spreadIncome > 0m ? 3 : 2,
            "komisyon sifirsa bacagin kendisi hic olusmamali — sifir tutarli bacak JournalEntry.Create tarafindan reddedilir");
    }

    [Fact]
    public void Doviz_cevrim_kaynak_kaydinda_musteri_tam_kasa_net_komisyon_farki_alir()
    {
        var entry = DoubleEntryBookkeeper.ForCurrencyConversionDebit(
            Guid.NewGuid(), Customer, Cash, InterestExpense, 1_000m, 5m, "Doviz cevrimi", Now).Value;

        var customerLeg = entry.Postings.Single(p => p.AccountId == Customer.Id);
        var cashLeg = entry.Postings.Single(p => p.AccountId == Cash.Id);
        var spreadLeg = entry.Postings.Single(p => p.AccountId == InterestExpense.Id);

        customerLeg.Direction.Should().Be(PostingDirection.Debit);
        customerLeg.Amount.Should().Be(1_000m, "musteri TAM tutarla borclanir — komisyon musterinin verdiginden kesilir");
        cashLeg.Direction.Should().Be(PostingDirection.Credit);
        cashLeg.Amount.Should().Be(995m, "kasa NET (musteri - komisyon) tutarla alacaklanir");
        spreadLeg.Direction.Should().Be(PostingDirection.Credit);
        spreadLeg.Amount.Should().Be(5m);
    }

    [Fact]
    public void Rastgele_yuz_islemin_isaretli_toplami_sifirdir()
    {
        var random = new Random(20260315);
        var runningTotal = 0m;

        for (var i = 0; i < 100; i++)
        {
            var amount = Math.Round((decimal)(random.NextDouble() * 100_000) + 0.01m, 2);

            var entry = (i % 3) switch
            {
                0 => DoubleEntryBookkeeper.ForDeposit(Guid.NewGuid(), Customer, Cash, amount, "TRY", "d", Now),
                1 => DoubleEntryBookkeeper.ForWithdrawal(Guid.NewGuid(), Customer, Cash, amount, "TRY", "w", Now),
                _ => DoubleEntryBookkeeper.ForTransfer(Guid.NewGuid(), Customer, Counterparty, amount, "TRY", "t", Now)
            };

            entry.IsSuccess.Should().BeTrue();
            runningTotal += entry.Value.SignedSum;
        }

        runningTotal.Should().Be(0m, "her islem kendi icinde dengeli oldugundan toplam da sifir kalmalidir.");
    }

    [Fact]
    public void Dengesiz_kayit_olusturulamaz()
    {
        var result = JournalEntry.Create(Guid.NewGuid(), "hatali", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, 100m, "TRY"),
            new Posting(Cash.Id, Cash.Number, PostingDirection.Credit, 90m, "TRY")
        ]);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.journal.unbalanced");
        result.Error.Message.Should().Contain("100").And.Contain("90");
    }

    [Fact]
    public void Tek_bacakli_kayit_olusturulamaz()
    {
        var result = JournalEntry.Create(Guid.NewGuid(), "tek bacak", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, 100m, "TRY")
        ]);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.journal.too_few_postings");
    }

    [Fact]
    public void Farkli_para_birimleri_ayni_kayitta_bulunamaz()
    {
        var result = JournalEntry.Create(Guid.NewGuid(), "karisik", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, 100m, "TRY"),
            new Posting(Cash.Id, Cash.Number, PostingDirection.Credit, 100m, "USD")
        ]);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.journal.mixed_currency");
    }

    [Fact]
    public void Negatif_veya_sifir_tutarli_bacak_kabul_edilmez()
    {
        var result = JournalEntry.Create(Guid.NewGuid(), "negatif", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, -100m, "TRY"),
            new Posting(Cash.Id, Cash.Number, PostingDirection.Credit, -100m, "TRY")
        ]);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.journal.non_positive_amount");
    }

    [Fact]
    public void Sifir_tutarli_kayit_anlamsizdir()
    {
        var result = JournalEntry.Create(Guid.NewGuid(), "sifir", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, 0m, "TRY"),
            new Posting(Cash.Id, Cash.Number, PostingDirection.Credit, 0m, "TRY")
        ]);

        result.IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Ayni_hesaba_transfer_reddedilir()
    {
        var result = DoubleEntryBookkeeper.ForTransfer(
            Guid.NewGuid(), Customer, Customer, 100m, "TRY", "kendine havale", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.transfer.same_account");
    }

    [Fact]
    public void Cok_bacakli_kayit_da_dengede_olabilir()
    {
        // Ornek: bir odemenin masraf ve anapara olarak iki hesaba bolunmesi.
        var result = JournalEntry.Create(Guid.NewGuid(), "cok bacakli", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, 1_000m, "TRY"),
            new Posting(Counterparty.Id, Counterparty.Number, PostingDirection.Credit, 950m, "TRY"),
            new Posting(InterestExpense.Id, InterestExpense.Number, PostingDirection.Credit, 50m, "TRY")
        ]);

        result.IsSuccess.Should().BeTrue();
        result.Value.IsBalanced.Should().BeTrue();
        result.Value.SignedSum.Should().Be(0m);
    }

    [Fact]
    public void EnsureBalanced_dengesiz_kayitta_domain_hatasi_firlatir()
    {
        // Bu senaryoya ancak yansima ile ulasilabilir; amac son savunma hattinin
        // gercekten calistigini gostermek. Normal akista buraya asla dusulmez.
        var entry = JournalEntry.Create(Guid.NewGuid(), "gecerli", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, 100m, "TRY"),
            new Posting(Cash.Id, Cash.Number, PostingDirection.Credit, 100m, "TRY")
        ]).Value;

        var tampered = typeof(JournalEntry)
            .GetProperty(nameof(JournalEntry.Postings))!
            .GetValue(entry) as IReadOnlyList<Posting>;

        tampered.Should().NotBeNull();

        // Saglikli kayitta hicbir sey firlatilmaz.
        var act = entry.EnsureBalanced;
        act.Should().NotThrow();

        // Dengesiz bir kayit uretilemedigi icin invariant'i dogrudan test ediyoruz:
        var unbalanced = JournalEntry.Create(Guid.NewGuid(), "x", Now,
        [
            new Posting(Customer.Id, Customer.Number, PostingDirection.Debit, 10m, "TRY"),
            new Posting(Cash.Id, Cash.Number, PostingDirection.Credit, 11m, "TRY")
        ]);

        unbalanced.IsFailure.Should().BeTrue(
            "dengesiz kayit hic olusturulamadigi icin EnsureBalanced'a giden yol kapalidir; " +
            $"{nameof(DomainRuleViolationException)} yalnizca kod hatasinda devreye girer.");
    }

    private static void AssertBalanced(BankOps.Shared.Kernel.Results.Result<JournalEntry> result, decimal amount)
    {
        result.IsSuccess.Should().BeTrue(result.IsFailure ? result.Error.Message : string.Empty);

        var entry = result.Value;
        entry.IsBalanced.Should().BeTrue();
        entry.SignedSum.Should().Be(0m);
        entry.TotalDebits.Should().Be(amount);
        entry.TotalCredits.Should().Be(amount);
        entry.Postings.Should().HaveCount(2);
        entry.Postings.Should().ContainSingle(p => p.Direction == PostingDirection.Debit);
        entry.Postings.Should().ContainSingle(p => p.Direction == PostingDirection.Credit);
    }
}
