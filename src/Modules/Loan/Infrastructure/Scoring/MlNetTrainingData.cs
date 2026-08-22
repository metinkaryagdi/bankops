using BankOps.Modules.Loan.Domain;
using Microsoft.ML.Data;

namespace BankOps.Modules.Loan.Infrastructure.Scoring;

/// <summary>Modelin gordugu tek satir: ozellikler + (yalnizca egitimde) etiket.</summary>
public sealed class LoanScoringRow
{
    [ColumnName("DebtToIncomeRatio")]
    public float DebtToIncomeRatio { get; set; }

    [ColumnName("IncomeMultiple")]
    public float IncomeMultiple { get; set; }

    [ColumnName("TermMonths")]
    public float TermMonths { get; set; }

    [ColumnName("MonthlyIncome")]
    public float MonthlyIncome { get; set; }

    [ColumnName("ExistingMonthlyDebt")]
    public float ExistingMonthlyDebt { get; set; }

    /// <summary>Yalnizca egitim verisinde dolu; skorlama aninda kullanilmaz.</summary>
    [ColumnName("Label")]
    public bool WillDefault { get; set; }
}

public sealed class LoanScoringPrediction
{
    [ColumnName("PredictedLabel")]
    public bool WillDefault { get; set; }

    public float Probability { get; set; }
}

/// <summary>
/// Sahte (synthetic) egitim verisi uretir.
/// <para>
/// KARAR NOTU — gercek gecmis kredi verisi bu projede YOK (demo/portfolyo urunu, gercek bir
/// banka gecmisi tasimiyor); model dosyasi da repoya GIRMIYOR (bkz. <c>MlNetRiskScoringStrategy</c>
/// XML yorumu). Bu ikisi birlikte tek yolu birakiyor: SABIT tohumlu (deterministik) sentetik
/// veri, her calistirmada AYNI modeli uretir — reprodüksiyon icin gercek veri kadar iyi olmasa
/// da, "hangi surumden geldigi bilinmeyen bir .zip dosyasina guvenmek" yerine kaynaktan
/// yeniden turetilebilir olmayi tercih ediyoruz.
/// </para>
/// <para>
/// Etiket (temerrut olasiligi), kural tabanli stratejinin AYNISI degil — bilerek farkli
/// agirliklandirilmis, gurultulu bir formuldur. Amac ML.NET'in kural motorunu ezberlemesi
/// degil, benzer ama BAGIMSIZ bir iliskiyi ogrenmesidir; aksi halde "iki strateji" demek
/// anlamsizlasirdi.
/// </para>
/// </summary>
public static class MlNetTrainingData
{
    /// <summary>Sabit tohum: her calistirma AYNI veriyi, dolayisiyla AYNI modeli uretir.</summary>
    public const int Seed = 1337;

    public const int SampleCount = 4000;

    public static IReadOnlyList<LoanScoringRow> Generate(int sampleCount = SampleCount, int seed = Seed)
    {
        var random = new Random(seed);
        var rows = new List<LoanScoringRow>(sampleCount);
        int[] termOptions = [12, 24, 36, 48, 60, 72, 84, 96, 120];

        for (var i = 0; i < sampleCount; i++)
        {
            var requestedAmount = (decimal)(20_000 + random.NextDouble() * 980_000);
            var termMonths = termOptions[random.Next(termOptions.Length)];
            var annualRate = (decimal)(15 + random.NextDouble() * 30);
            var monthlyIncome = (decimal)(8_000 + random.NextDouble() * 142_000);
            var existingMonthlyDebt = (decimal)((double)monthlyIncome * random.NextDouble() * 0.5);

            var installment = LoanApplication.CalculateInstallment(requestedAmount, annualRate, termMonths);
            var dti = monthlyIncome > 0m
                ? (double)((existingMonthlyDebt + installment) / monthlyIncome)
                : 9d;
            var incomeMultiple = monthlyIncome > 0m ? (double)(requestedAmount / monthlyIncome) : 999d;

            var probability = DefaultProbability(dti, incomeMultiple, termMonths, (double)monthlyIncome, (double)existingMonthlyDebt, random);

            rows.Add(new LoanScoringRow
            {
                DebtToIncomeRatio = (float)dti,
                IncomeMultiple = (float)incomeMultiple,
                TermMonths = termMonths,
                MonthlyIncome = (float)monthlyIncome,
                ExistingMonthlyDebt = (float)existingMonthlyDebt,
                WillDefault = random.NextDouble() < probability
            });
        }

        return rows;
    }

    /// <summary>
    /// Kural tabanli stratejiden BAGIMSIZ, ayrica agirliklandirilmis ve gurultulu bir
    /// temerrut olasiligi formulu. Gercek bir riskin nasil davranacagina dair akla yatkin
    /// ama kural motorunun bir kopyasi OLMAYAN bir iliski uretir.
    /// </summary>
    private static double DefaultProbability(
        double dti, double incomeMultiple, int termMonths, double monthlyIncome, double existingMonthlyDebt, Random random)
    {
        var risk = 0.03
            + Math.Max(0, dti - 0.30) * 0.55
            + Math.Max(0, incomeMultiple - 10) * 0.008
            + (termMonths > 60 ? 0.07 : termMonths > 36 ? 0.03 : 0)
            + (monthlyIncome < 25_000 ? 0.09 : 0)
            - (existingMonthlyDebt == 0 ? 0.015 : 0);

        var noise = (random.NextDouble() - 0.5) * 0.15;

        return Math.Clamp(risk + noise, 0.01, 0.98);
    }
}
