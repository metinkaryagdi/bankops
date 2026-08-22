using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Primitives;

namespace BankOps.Modules.Ledger.Tests;

public sealed class InterestAccrualTests
{
    private static readonly DateTimeOffset Now = TestAccounts.Now;
    private static readonly DateOnly BusinessDate = new(2026, 3, 15);

    [Fact]
    public void Gunluk_faiz_ACT_365_ile_hesaplanir()
    {
        // 100.000 TL, yillik %36.5 -> gunluk 100.000 * 0.365 / 365 = 100,00 TL
        var account = TestAccounts.Customer(
            openingBalance: 100_000m, kind: AccountKind.CustomerSavings, annualRate: 36.5m);

        var interestGl = TestAccounts.InterestExpense();

        var accrued = account.AccrueDailyInterest(Guid.NewGuid(), "eod-1", BusinessDate, interestGl.Id, Now);

        accrued.IsSuccess.Should().BeTrue();
        accrued.Value.Amount.Should().Be(100m);
    }

    [Fact]
    public void Ayni_is_gunu_icin_faiz_iki_kez_tahakkuk_ettirilemez()
    {
        var account = TestAccounts.Customer(
            openingBalance: 100_000m, kind: AccountKind.CustomerSavings, annualRate: 36.5m);

        var interestGl = TestAccounts.InterestExpense();

        var first = account.AccrueDailyInterest(Guid.NewGuid(), "eod-1", BusinessDate, interestGl.Id, Now);
        first.IsSuccess.Should().BeTrue();
        account.Evolve(first.Value);

        var second = account.AccrueDailyInterest(Guid.NewGuid(), "eod-2", BusinessDate, interestGl.Id, Now);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("ledger.interest.already_accrued");
    }

    [Fact]
    public void Ertesi_gun_faiz_yeniden_islenebilir_ve_bilesik_etki_olusur()
    {
        var account = TestAccounts.Customer(
            openingBalance: 100_000m, kind: AccountKind.CustomerSavings, annualRate: 36.5m);

        var interestGl = TestAccounts.InterestExpense();

        account.Evolve(account.AccrueDailyInterest(Guid.NewGuid(), "d1", BusinessDate, interestGl.Id, Now).Value);
        account.Balance.Should().Be(100_100m);

        var nextDay = account.AccrueDailyInterest(
            Guid.NewGuid(), "d2", BusinessDate.AddDays(1), interestGl.Id, Now.AddDays(1));

        nextDay.IsSuccess.Should().BeTrue();
        nextDay.Value.Amount.Should().Be(100.1m, "faiz artik 100.100 TL uzerinden hesaplanir.");
    }

    [Fact]
    public void Faiz_orani_olmayan_hesaba_faiz_islenmez()
    {
        var account = TestAccounts.Customer(openingBalance: 100_000m, annualRate: 0m);
        var interestGl = TestAccounts.InterestExpense();

        var result = account.AccrueDailyInterest(Guid.NewGuid(), "r", BusinessDate, interestGl.Id, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.interest.no_rate");
    }

    [Fact]
    public void Bakiyesi_olmayan_hesaba_faiz_islenmez()
    {
        var account = TestAccounts.Customer(kind: AccountKind.CustomerSavings, annualRate: 36.5m);
        var interestGl = TestAccounts.InterestExpense();

        var result = account.AccrueDailyInterest(Guid.NewGuid(), "r", BusinessDate, interestGl.Id, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.interest.no_balance");
    }

    [Fact]
    public void Kurusun_altinda_kalan_faiz_islenmez()
    {
        // 1 TL, yillik %1 -> gunluk 0,0000273 TL -> 0,00'a yuvarlanir.
        var account = TestAccounts.Customer(
            openingBalance: 1m, kind: AccountKind.CustomerSavings, annualRate: 1m);

        var interestGl = TestAccounts.InterestExpense();

        var result = account.AccrueDailyInterest(Guid.NewGuid(), "r", BusinessDate, interestGl.Id, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("ledger.interest.negligible");
    }
}

public sealed class IdempotencyKeyTests
{
    [Fact]
    public void Ayni_request_id_daima_ayni_transaction_id_uretir()
    {
        const string requestId = "teller-42-2026-03-15T10:00:00Z";

        var first = DeterministicGuid.From("ledger.deposit", requestId);
        var second = DeterministicGuid.From("ledger.deposit", requestId);

        second.Should().Be(first,
            "tekrar gonderilen istek, kaybeden tarafta bile ayni islem kimligini dondurebilmelidir.");
    }

    [Fact]
    public void Farkli_islem_tipleri_ayni_request_id_icin_cakismaz()
    {
        const string requestId = "ayni-anahtar";

        var deposit = DeterministicGuid.From("ledger.deposit", requestId);
        var withdraw = DeterministicGuid.From("ledger.withdraw", requestId);
        var transfer = DeterministicGuid.From("ledger.transfer", requestId);

        new[] { deposit, withdraw, transfer }.Distinct().Should().HaveCount(3);
    }

    [Fact]
    public void Farkli_request_id_farkli_transaction_id_uretir()
    {
        var ids = Enumerable.Range(0, 1_000)
            .Select(i => DeterministicGuid.From("ledger.deposit", $"req-{i}"))
            .ToHashSet();

        ids.Should().HaveCount(1_000, "kimlik uretimi carpismamalidir.");
    }

    [Fact]
    public void Uretilen_kimlik_gecerli_bir_UUID_v5_bicimindedir()
    {
        var id = DeterministicGuid.From("test");
        var bytes = id.ToByteArray(bigEndian: true);

        // RFC 4122: 6. bayttaki ust nibble surum, 8. bayttaki ust bitler varyanttir.
        (bytes[6] >> 4).Should().Be(5);
        (bytes[8] & 0xC0).Should().Be(0x80);
    }
}

public sealed class MoneyTests
{
    [Fact]
    public void Farkli_para_birimleri_toplanamaz()
    {
        var lira = Money.Of(100m, "TRY");
        var dolar = Money.Of(100m, "USD");

        var act = () => lira.Add(dolar);

        act.Should().Throw<InvalidOperationException>().WithMessage("*TRY*USD*");
    }

    [Fact]
    public void Tutar_iki_ondaliga_yuvarlanir()
    {
        Money.Of(10.005m).Amount.Should().Be(10.01m);
        Money.Of(10.004m).Amount.Should().Be(10.00m);
    }

    [Fact]
    public void Pozitif_fabrika_sifir_ve_negatifi_reddeder()
    {
        var zero = () => Money.Positive(0m);
        var negative = () => Money.Positive(-1m);

        zero.Should().Throw<ArgumentOutOfRangeException>();
        negative.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Gecersiz_para_birimi_kodu_reddedilir()
    {
        var act = () => Money.Of(1m, "TRYX");
        act.Should().Throw<ArgumentException>();
    }
}
