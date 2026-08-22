using BankOps.Modules.Loan.Domain;

namespace BankOps.Modules.Loan.Application.Scoring;

/// <summary>
/// Risk skorlama stratejisi.
/// <para>
/// Iki implementasyon vardir: <see cref="RuleBasedRiskScoringStrategy"/> (sampiyon, varsayilan
/// aktif) ve ML.NET tabanli <c>MlNetRiskScoringStrategy</c> (meydan okuyucu — Loan modulunun
/// Infrastructure katmaninda; Domain/Application ML.NET tanimaz). Aktif strateji
/// <c>BankOps:Loan:UseMlNetScoring</c> ile secilir (bkz. <c>LoanModule</c>). ML.NET stratejisi
/// AKTIF EDILDIGINDE, her skorlama cagrisinda sampiyonu da ayrica (sonucu ATMADAN, yalnizca
/// gozlem icin) cagirip iki sonucu karsilastirarak loglar (champion/challenger).
/// </para>
/// </summary>
public interface IRiskScoringStrategy
{
    string Name { get; }

    RiskAssessment Score(RiskScoringInput input);
}

public sealed record RiskScoringInput(
    decimal RequestedAmount,
    int TermMonths,
    decimal AnnualInterestRatePercent,
    decimal MonthlyIncome,
    decimal ExistingMonthlyDebt);

/// <summary>
/// Kural tabanli skorlama. 100 puandan baslar, risk faktorleri puan duser.
/// Her dusus bir GEREKCE ile birlikte kaydedilir — kredi kararinin aciklanabilir olmasi
/// hem denetim hem de musteriye geri bildirim acisindan zorunludur.
/// </summary>
public sealed class RuleBasedRiskScoringStrategy : IRiskScoringStrategy
{
    public string Name => "rule-based-v1";

    public RiskAssessment Score(RiskScoringInput input)
    {
        var reasons = new List<string>();
        var score = 100;

        var installment = LoanApplication.CalculateInstallment(
            input.RequestedAmount, input.AnnualInterestRatePercent, input.TermMonths);

        var totalMonthlyDebt = input.ExistingMonthlyDebt + installment;
        var dti = input.MonthlyIncome > 0m
            ? decimal.Round(totalMonthlyDebt / input.MonthlyIncome, 4, MidpointRounding.AwayFromZero)
            : 999m;

        // 1) Borc / gelir orani — en agirlikli faktor.
        switch (dti)
        {
            case > 0.60m:
                score -= 45;
                reasons.Add($"Borc/gelir orani cok yuksek (%{dti * 100:F0}): -45 puan.");
                break;
            case > 0.45m:
                score -= 30;
                reasons.Add($"Borc/gelir orani yuksek (%{dti * 100:F0}): -30 puan.");
                break;
            case > 0.30m:
                score -= 15;
                reasons.Add($"Borc/gelir orani orta seviyede (%{dti * 100:F0}): -15 puan.");
                break;
            default:
                reasons.Add($"Borc/gelir orani saglikli (%{dti * 100:F0}): puan dusumu yok.");
                break;
        }

        // 2) Kredi tutari / aylik gelir carpani.
        var incomeMultiple = input.MonthlyIncome > 0m ? input.RequestedAmount / input.MonthlyIncome : 999m;
        switch (incomeMultiple)
        {
            case > 24m:
                score -= 20;
                reasons.Add($"Talep edilen tutar aylik gelirin {incomeMultiple:F1} katı: -20 puan.");
                break;
            case > 12m:
                score -= 10;
                reasons.Add($"Talep edilen tutar aylik gelirin {incomeMultiple:F1} katı: -10 puan.");
                break;
        }

        // 3) Vade uzunlugu — uzun vade belirsizligi artirir.
        if (input.TermMonths > 60)
        {
            score -= 10;
            reasons.Add($"Vade uzun ({input.TermMonths} ay): -10 puan.");
        }
        else if (input.TermMonths > 36)
        {
            score -= 5;
            reasons.Add($"Vade orta-uzun ({input.TermMonths} ay): -5 puan.");
        }

        // 4) Dusuk gelir bandi.
        if (input.MonthlyIncome < 25_000m)
        {
            score -= 10;
            reasons.Add($"Aylik gelir dusuk bantta ({input.MonthlyIncome:N0} TL): -10 puan.");
        }

        // 5) Mevcut borcu olmayan musteriye kucuk bir pozitif ayrisma.
        if (input.ExistingMonthlyDebt == 0m)
        {
            score += 5;
            reasons.Add("Kayitli mevcut borc yok: +5 puan.");
        }

        var assessment = RiskAssessment.Create(score, Name, reasons, dti);

        reasons.Add($"Sonuc: {assessment.Score} puan, {assessment.Grade} notu" +
                    (assessment.IsAutoReject ? " — otomatik red esiginin altinda." : "."));

        return RiskAssessment.Create(score, Name, reasons, dti);
    }
}
