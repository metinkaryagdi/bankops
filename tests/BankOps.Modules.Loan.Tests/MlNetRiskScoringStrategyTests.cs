using BankOps.Modules.Loan.Application.Scoring;
using BankOps.Modules.Loan.Domain;
using BankOps.Modules.Loan.Infrastructure.Scoring;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace BankOps.Modules.Loan.Tests;

/// <summary>Cagrilan log mesajlarini biriktiren minimal sahte logger.</summary>
internal sealed class CapturingLogger<T> : ILogger<T>
{
    public List<string> Messages { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel, EventId eventId, TState state, Exception? exception,
        Func<TState, Exception?, string> formatter) =>
        Messages.Add(formatter(state, exception));
}

/// <summary>
/// ML.NET tabanli "meydan okuyucu" stratejisi. Kural tabanli stratejinin aksine ML.NET'in
/// urettigi PUAN tam olarak hesaplanamaz (egitilmis bir modelin ciktisidir); bu yuzden
/// burada dogrulanan sey belirli bir sayi degil, stratejinin SOZLESMESI: gecerli bir
/// <see cref="RiskAssessment"/> uretmesi, sampiyondan farkli isimlenmesi, YONLU olarak
/// makul davranmasi (daha kotu girdi -> daha yuksek temerrut olasiligi -> daha dusuk puan
/// EGILIMI) ve deterministik olmasi (sabit tohum).
/// </summary>
public sealed class MlNetRiskScoringStrategyTests
{
    private static MlNetRiskScoringStrategy CreateStrategy() =>
        new(new RuleBasedRiskScoringStrategy(), NullLogger<MlNetRiskScoringStrategy>.Instance);

    private static RiskScoringInput HealthyApplicant() => new(
        RequestedAmount: 100_000m,
        TermMonths: 24,
        AnnualInterestRatePercent: 24m,
        MonthlyIncome: 60_000m,
        ExistingMonthlyDebt: 0m);

    private static RiskScoringInput RiskyApplicant() => new(
        RequestedAmount: 900_000m,
        TermMonths: 96,
        AnnualInterestRatePercent: 40m,
        MonthlyIncome: 15_000m,
        ExistingMonthlyDebt: 7_000m);

    [Fact]
    public void Gecerli_bir_degerlendirme_uretir()
    {
        var strategy = CreateStrategy();

        var assessment = strategy.Score(HealthyApplicant());

        assessment.Score.Should().BeInRange(RiskAssessment.MinScore, RiskAssessment.MaxScore);
        assessment.Strategy.Should().Be("ml-net-v1");
        assessment.Reasons.Should().NotBeEmpty();
    }

    [Fact]
    public void Strateji_adi_kural_tabanliyla_carpismaz()
    {
        CreateStrategy().Name.Should().Be("ml-net-v1").And.NotBe(new RuleBasedRiskScoringStrategy().Name);
    }

    [Fact]
    public void Ayni_girdi_ayni_puanu_uretir_sabit_tohum_deterministiktir()
    {
        var strategy = CreateStrategy();
        var input = HealthyApplicant();

        strategy.Score(input).Score.Should().Be(strategy.Score(input).Score);
    }

    [Fact]
    public void Riskli_basvuru_saglikli_basvurudan_daha_dusuk_yonlu_puan_egilimi_gosterir()
    {
        // Egitilmis bir modelin ciktisi tam sayisal olarak on gorulemez; ama acikca daha
        // riskli bir profil (yuksek borc/gelir, dusuk gelir, uzun vade) sistematik olarak
        // daha dusuk puan vermelidir — aksi halde model rastgeleden farksiz demektir.
        var strategy = CreateStrategy();

        var healthy = strategy.Score(HealthyApplicant());
        var risky = strategy.Score(RiskyApplicant());

        risky.Score.Should().BeLessThan(healthy.Score);
    }

    [Fact]
    public void Gerekceler_modelin_gordugu_girdileri_seffaf_sekilde_raporlar()
    {
        var strategy = CreateStrategy();

        var assessment = strategy.Score(HealthyApplicant());

        assessment.Reasons.Should().Contain(reason => reason.Contains("temerrut olasiligini", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Her_skorlama_sampiyonu_da_cagirip_karsilastirmasini_loglar()
    {
        var logger = new CapturingLogger<MlNetRiskScoringStrategy>();
        var strategy = new MlNetRiskScoringStrategy(new RuleBasedRiskScoringStrategy(), logger);

        strategy.Score(HealthyApplicant());

        // Sampiyonun (rule-based-v1) sonucu ATILMAZ ama GOZLEM icin loglanir — champion/challenger.
        logger.Messages.Should().ContainSingle(message =>
            message.Contains("rule-based-v1", StringComparison.Ordinal)
            && message.Contains("ml-net-v1", StringComparison.Ordinal));
    }
}
