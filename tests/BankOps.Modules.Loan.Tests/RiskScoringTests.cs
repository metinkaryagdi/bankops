using BankOps.Modules.Loan.Application.Scoring;
using BankOps.Modules.Loan.Domain;

namespace BankOps.Modules.Loan.Tests;

public sealed class RiskScoringTests
{
    private readonly RuleBasedRiskScoringStrategy _strategy = new();

    [Fact]
    public void Saglikli_profil_yuksek_skor_alir()
    {
        var assessment = _strategy.Score(new RiskScoringInput(
            RequestedAmount: 60_000m,
            TermMonths: 24,
            AnnualInterestRatePercent: 42m,
            MonthlyIncome: 85_000m,
            ExistingMonthlyDebt: 0m));

        assessment.Score.Should().BeGreaterThanOrEqualTo(85);
        assessment.Grade.Should().Be("A");
        assessment.IsAutoReject.Should().BeFalse();
        assessment.DebtToIncomeRatio.Should().BeLessThan(0.30m);
    }

    [Fact]
    public void Asiri_borclu_profil_otomatik_reddedilir()
    {
        var assessment = _strategy.Score(new RiskScoringInput(
            RequestedAmount: 400_000m,
            TermMonths: 72,
            AnnualInterestRatePercent: 45m,
            MonthlyIncome: 32_000m,
            ExistingMonthlyDebt: 9_500m));

        assessment.IsAutoReject.Should().BeTrue();
        assessment.Grade.Should().Be("E");
        assessment.Score.Should().BeLessThan(RiskAssessment.AutoRejectThreshold);
    }

    [Fact]
    public void Skor_gerekceleri_her_zaman_uretilir()
    {
        var assessment = _strategy.Score(new RiskScoringInput(
            200_000m, 48, 40m, 60_000m, 4_000m));

        assessment.Reasons.Should().NotBeEmpty(
            "kredi karari aciklanabilir olmalidir: hangi faktor kac puan dusurdu?");

        assessment.Reasons.Should().Contain(reason => reason.Contains("Borc/gelir"));
    }

    [Fact]
    public void Skor_daima_sifir_yuz_araligindadir()
    {
        var extremeCases = new[]
        {
            new RiskScoringInput(1m, 3, 0m, 1_000_000m, 0m),
            new RiskScoringInput(5_000_000m, 120, 200m, 1m, 1_000_000m),
            new RiskScoringInput(100_000m, 60, 45m, 30_000m, 0m)
        };

        foreach (var input in extremeCases)
        {
            var assessment = _strategy.Score(input);
            assessment.Score.Should().BeInRange(RiskAssessment.MinScore, RiskAssessment.MaxScore);
        }
    }

    [Theory]
    [InlineData(100, "A")]
    [InlineData(85, "A")]
    [InlineData(84, "B")]
    [InlineData(70, "B")]
    [InlineData(69, "C")]
    [InlineData(55, "C")]
    [InlineData(54, "D")]
    [InlineData(40, "D")]
    [InlineData(39, "E")]
    [InlineData(0, "E")]
    public void Not_esikleri_beklendigi_gibidir(int score, string expectedGrade) =>
        RiskAssessment.GradeFor(score).Should().Be(expectedGrade);

    [Fact]
    public void Ayni_girdi_daima_ayni_skoru_uretir()
    {
        var input = new RiskScoringInput(250_000m, 36, 41m, 70_000m, 3_000m);

        var first = _strategy.Score(input);
        var second = _strategy.Score(input);

        second.Score.Should().Be(first.Score);
        second.Grade.Should().Be(first.Grade);
        second.DebtToIncomeRatio.Should().Be(first.DebtToIncomeRatio);
    }

    [Fact]
    public void Strateji_adi_skorla_birlikte_kaydedilir()
    {
        var assessment = _strategy.Score(new RiskScoringInput(50_000m, 12, 40m, 50_000m, 0m));

        assessment.Strategy.Should().Be("rule-based-v1",
            "hangi model/kural setinin karar verdigi denetim icin saklanmalidir.");
    }
}
