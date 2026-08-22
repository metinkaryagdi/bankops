using BankOps.Modules.Compliance.Domain;
using BankOps.Modules.Compliance.Domain.Rules;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Compliance.Tests;

/// <summary>
/// AML kurallarinin SINIR DEGERLERI.
/// <para>
/// Kural motorunda asil risk "hic tetiklenmiyor" degil, "bir kurus farkla yanlis tarafta
/// kaliyor" hatasidir: esigin bir altinda susmali, bir ustunde konusmalidir. Kurallar saf
/// fonksiyon oldugu icin bu, veritabani olmadan dogrudan olculebilir.
/// </para>
/// </summary>
public sealed class AmlRuleBoundaryTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid Teller = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static TransactionObservation Movement(
        decimal amount,
        MovementDirection direction = MovementDirection.Debit,
        DateTimeOffset? at = null) =>
        new(
            Guid.NewGuid(), Account, "TR000000000001", Guid.NewGuid(), direction,
            direction == MovementDirection.Debit ? MovementType.Withdrawal : MovementType.Deposit,
            amount, "TRY", balanceAfter: 1_000_000m, counterpartyAccountId: null,
            Branch, Teller, at ?? Now);

    /// <summary>
    /// Tetikleyen hareket gecmise DAHILDIR — tarama handler'i da onu listeye ekler.
    /// Kurali gercek calisma sekliyle olcmek icin ayni sey burada da yapilir.
    /// </summary>
    private static AmlEvaluationContext Context(
        TransactionObservation trigger,
        IEnumerable<TransactionObservation>? history = null,
        AmlRuleOptions? options = null) =>
        new(trigger, [.. history ?? [], trigger], options ?? new AmlRuleOptions(), Now);

    // ---------------------------------------------------------------- AML.DAILY_LIMIT

    [Fact]
    public void Gunluk_limit_esigin_tam_uzerinde_tetiklenmez()
    {
        var options = new AmlRuleOptions();
        var trigger = Movement(options.DailyOutgoingLimit);

        // Kural "> limit" arar; tam limit kadar cikis HENUZ ihlal degildir.
        new DailyOutgoingLimitRule().Evaluate(Context(trigger, options: options)).Should().BeNull();
    }

    [Fact]
    public void Gunluk_limit_bir_kurus_asildiginda_tetiklenir()
    {
        var options = new AmlRuleOptions();
        var trigger = Movement(options.DailyOutgoingLimit + 0.01m);

        var finding = new DailyOutgoingLimitRule().Evaluate(Context(trigger, options: options));

        finding.Should().NotBeNull();
        finding!.RuleCode.Should().Be("AML.DAILY_LIMIT");
        finding.Severity.Should().Be(RiskSeverity.Medium);
    }

    [Fact]
    public void Gunluk_limit_ayni_gunun_cikislarini_toplar()
    {
        var options = new AmlRuleOptions();
        var history = new[]
        {
            Movement(150_000m, at: Now.AddHours(-3)),
            Movement(90_000m, at: Now.AddHours(-1))
        };

        // 150k + 90k + 11k = 251k > 250k
        var finding = new DailyOutgoingLimitRule().Evaluate(Context(Movement(11_000m), history, options));

        finding.Should().NotBeNull();
    }

    [Fact]
    public void Gunluk_limit_baska_gunun_cikislarini_saymaz()
    {
        var options = new AmlRuleOptions();
        var history = new[] { Movement(240_000m, at: Now.AddDays(-1)) };

        new DailyOutgoingLimitRule().Evaluate(Context(Movement(11_000m), history, options)).Should().BeNull();
    }

    [Theory]
    [InlineData(750_000, RiskSeverity.Medium)]      // limit x 3: tam sinirda hala Medium
    [InlineData(750_000.01, RiskSeverity.High)]     // sinirin bir kurus ustunde High
    public void Gunluk_limit_siddeti_uc_kat_esiginde_yukselir(decimal amount, RiskSeverity expected)
    {
        var finding = new DailyOutgoingLimitRule().Evaluate(Context(Movement(amount)));

        finding.Should().NotBeNull();
        finding!.Severity.Should().Be(expected);
    }

    [Fact]
    public void Gunluk_limit_para_girisinde_hic_degerlendirilmez()
    {
        var trigger = Movement(1_000_000m, MovementDirection.Credit);

        // Musterinin parasini alamamasi bir uyum tedbiri degil, yeni bir problemdir.
        new DailyOutgoingLimitRule().Evaluate(Context(trigger)).Should().BeNull();
    }

    // ------------------------------------------------------------------- AML.VELOCITY

    [Fact]
    public void Hiz_kontrolu_esigin_bir_altinda_tetiklenmez()
    {
        var options = new AmlRuleOptions();
        var history = Enumerable
            .Range(1, options.VelocityThresholdCount - 2)
            .Select(i => Movement(100m, at: Now.AddMinutes(-i)))
            .ToList();

        // gecmis (3) + tetikleyen (1) = 4 < 5
        new TransactionVelocityRule().Evaluate(Context(Movement(100m), history, options)).Should().BeNull();
    }

    [Fact]
    public void Hiz_kontrolu_esige_ulasinca_tetiklenir()
    {
        var options = new AmlRuleOptions();
        var history = Enumerable
            .Range(1, options.VelocityThresholdCount - 1)
            .Select(i => Movement(100m, at: Now.AddMinutes(-i)))
            .ToList();

        // gecmis (4) + tetikleyen (1) = 5 >= 5
        var finding = new TransactionVelocityRule().Evaluate(Context(Movement(100m), history, options));

        finding.Should().NotBeNull();
        finding!.RuleCode.Should().Be("AML.VELOCITY");
        finding.Severity.Should().Be(RiskSeverity.Medium);
    }

    [Fact]
    public void Hiz_kontrolu_penceresinin_disindaki_islemleri_saymaz()
    {
        var options = new AmlRuleOptions();
        var windowStart = Now.AddMinutes(-options.VelocityWindowMinutes);

        var insideWindow = new[]
        {
            Movement(100m, at: windowStart),                 // sinirda: SAYILIR
            Movement(100m, at: Now.AddMinutes(-2)),
            Movement(100m, at: Now.AddMinutes(-1))
        };
        var outsideWindow = new[]
        {
            Movement(100m, at: windowStart.AddSeconds(-1)),  // sinirin bir saniye disinda
            Movement(100m, at: windowStart.AddMinutes(-30))
        };

        // pencere ici 3 + tetikleyen 1 = 4 < 5
        new TransactionVelocityRule()
            .Evaluate(Context(Movement(100m), [.. insideWindow, .. outsideWindow], options))
            .Should().BeNull();

        // pencereye bir islem daha girince 5 olur
        var finding = new TransactionVelocityRule().Evaluate(
            Context(Movement(100m), [.. insideWindow, .. outsideWindow, Movement(100m, at: Now.AddMinutes(-3))], options));

        finding.Should().NotBeNull();
    }

    // --------------------------------------------------------------- AML.ROUND_AMOUNT

    [Theory]
    [InlineData(9_999.99)]  // asgari tutarin altinda
    [InlineData(10_001)]    // yuvarlak degil
    [InlineData(15_000)]    // adimin tam kati degil
    public void Yuvarlak_tutar_kurali_uymayan_tutarlarda_susar(decimal amount) =>
        new RoundAmountRule().Evaluate(Context(Movement(amount))).Should().BeNull();

    [Theory]
    [InlineData(10_000)]
    [InlineData(100_000)]
    public void Yuvarlak_tutar_kurali_adimin_tam_katlarinda_tetiklenir(decimal amount)
    {
        var finding = new RoundAmountRule().Evaluate(Context(Movement(amount)));

        finding.Should().NotBeNull();
        finding!.RuleCode.Should().Be("AML.ROUND_AMOUNT");

        // Tek basina sucu isaret etmez; dusuk siddetle isaretlenir.
        finding.Severity.Should().Be(RiskSeverity.Low);
    }

    [Fact]
    public void Yuvarlak_tutar_asgari_esigi_ayrica_uygulanir()
    {
        // Asgari tutar adimdan buyuk secildiginde, "yuvarlak ama kucuk" tutarlar elenmelidir.
        var options = new AmlRuleOptions { RoundAmountMinimum = 50_000m, RoundAmountStep = 10_000m };

        new RoundAmountRule().Evaluate(Context(Movement(40_000m), options: options)).Should().BeNull();
        new RoundAmountRule().Evaluate(Context(Movement(50_000m), options: options)).Should().NotBeNull();
    }

    [Fact]
    public void Yuvarlak_tutar_adimi_sifirsa_kural_devre_disi_kalir()
    {
        var options = new AmlRuleOptions { RoundAmountStep = 0m };

        // Sifira bolme yerine sessiz devre disi: yanlis konfigurasyon gise islemini durdurmamali.
        new RoundAmountRule().Evaluate(Context(Movement(100_000m), options: options)).Should().BeNull();
    }

    // ---------------------------------------------------------------- AML.STRUCTURING

    private static AmlRuleOptions StructuringOptions() => new();

    private static TransactionObservation NearThreshold(DateTimeOffset at) => Movement(9_500m, at: at);

    [Fact]
    public void Esik_alti_bolme_kurali_esigin_bir_altinda_tetiklenmez()
    {
        var options = StructuringOptions();
        var history = new[] { NearThreshold(Now.AddHours(-5)) };

        // gecmis (1) + tetikleyen (1) = 2 < 3
        new StructuringRule().Evaluate(Context(NearThreshold(Now), history, options)).Should().BeNull();
    }

    [Fact]
    public void Esik_alti_bolme_kurali_esige_ulasinca_tetiklenir()
    {
        var options = StructuringOptions();
        var history = new[] { NearThreshold(Now.AddHours(-5)), NearThreshold(Now.AddHours(-2)) };

        var finding = new StructuringRule().Evaluate(Context(NearThreshold(Now), history, options));

        finding.Should().NotBeNull();
        finding!.RuleCode.Should().Be("AML.STRUCTURING");

        // Klasik bir kacinma desenidir: yuksek siddet.
        finding.Severity.Should().Be(RiskSeverity.High);
    }

    [Theory]
    [InlineData(8_999.99, false)]  // "esige yakin" araliginin bir kurus altinda
    [InlineData(9_000, true)]      // aralik sinirinda: sayilir
    [InlineData(9_999.99, true)]
    [InlineData(10_000, false)]    // esigin kendisi: bolme degil, dogrudan bildirim
    public void Esik_alti_bolme_yalnizca_esige_yakin_tutarlari_sayar(decimal amount, bool shouldTrigger)
    {
        var options = StructuringOptions();
        var history = new[] { Movement(amount, at: Now.AddHours(-5)), Movement(amount, at: Now.AddHours(-2)) };

        var finding = new StructuringRule().Evaluate(Context(Movement(amount), history, options));

        (finding is not null).Should().Be(shouldTrigger);
    }

    [Fact]
    public void Esik_alti_bolme_pencere_disini_ve_girisleri_saymaz()
    {
        var options = StructuringOptions();
        var history = new[]
        {
            NearThreshold(Now.AddHours(-options.StructuringWindowHours - 1)),          // pencere disi
            Movement(9_500m, MovementDirection.Credit, Now.AddHours(-2))               // para girisi
        };

        new StructuringRule().Evaluate(Context(NearThreshold(Now), history, options)).Should().BeNull();
    }
}
