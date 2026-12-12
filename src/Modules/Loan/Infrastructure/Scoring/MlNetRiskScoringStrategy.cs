using BankOps.Modules.Loan.Application.Scoring;
using BankOps.Modules.Loan.Domain;
using Microsoft.Extensions.Logging;
using Microsoft.ML;

namespace BankOps.Modules.Loan.Infrastructure.Scoring;

/// <summary>
/// ML.NET tabanli risk skorlama: bir ikili siniflandirici (temerrut olasiligi) egitir ve
/// olasiligi 0-100 puana cevirir.
/// <para>
/// <b>KARAR NOTU — model dosyasi repoya girmiyor.</b> Egitim, sabit tohumlu (bkz.
/// <see cref="MlNetTrainingData.Seed"/>) sentetik veriden HER SEFERINDE ayni sonucu uretir;
/// bu yuzden kalici bir <c>.zip</c> model dosyasi ekleyip surum kontrolune sokmak yerine
/// model KAYNAKTAN yeniden turetiliyor (ilk kullanimda, tembel ve tek seferlik). Tercih
/// nedeni: (1) ikili bir .zip dosyasi diff'lenemez ve neden degistigini kod incelemesinde
/// gormek imkansizdir, (2) ozellik kodlamasi (feature encoding) degisirse eski bir .zip
/// SESSIZCE uyumsuz kalabilir — kaynaktan uretmek bu sinifi bir hata sinifini tamamen
/// ortadan kaldirir, (3) veri kucuk (4.000 satir) oldugu icin egitim maliyeti gozardi
/// edilebilir (~saniyenin altinda). Bedel: ilk skorlama cagrisi egitim suresini tasir —
/// bu strateji varsayilan olarak AKTIF DEGILDIR (bkz. <c>LoanModule</c>,
/// <c>BankOps:Loan:UseMlNetScoring</c>), yani bu bedel yalnizca acikca devreye alinirsa
/// odenir.
/// </para>
/// <para>
/// <b>KARAR NOTU — champion/challenger.</b> Kural tabanli strateji (<see cref="RuleBasedRiskScoringStrategy"/>)
/// "sampiyon" (uretimde kanitlanmis, aciklanabilir taban cizgisi) olarak KALIR. Bu sinif
/// "meydan okuyucu"dur: her cagrida KENDI sonucunun yaninda sampiyonun sonucunu da hesaplar
/// ve ikisini karsilastirarak loglar — model DAHA once hicbir gercek karari etkilemeden,
/// sessizce izlenebilir. Aktif strateji olarak secilse bile donen sonuc kendisidir; sampiyon
/// yalnizca KARSILASTIRMA icin cagrilir, sonucu ATILMAZ (log'a yazilir).
/// </para>
/// <para>
/// <b>Aciklanabilirlik farki.</b> Kural tabanli stratejide her puan dususunun bir GEREKCESI
/// vardir (README "Karar notu"). ML.NET modeli boyle bir ayristirilabilir gerekce zinciri
/// URETMEZ — per-ornek ozellik katkisi (SHAP benzeri) bu projenin kapsami disidir. Bu yuzden
/// dondurulen <see cref="RiskAssessment.Reasons"/> bir "puan neden dustu" aciklamasi degil,
/// modelin GORDUGU ozellikleri ve tahmin edilen olasiligi seffaf sekilde raporlayan bir
/// ozettir — kullanici en azindan hangi girdilerin degerlendirildigini gorebilir.
/// </para>
/// </summary>
public sealed class MlNetRiskScoringStrategy : IRiskScoringStrategy
{
    public string Name => "ml-net-v1";

    private readonly RuleBasedRiskScoringStrategy _champion;
    private readonly ILogger<MlNetRiskScoringStrategy> _logger;
    private readonly Lazy<(MLContext Context, ITransformer Model)> _trained;

    public MlNetRiskScoringStrategy(RuleBasedRiskScoringStrategy champion, ILogger<MlNetRiskScoringStrategy> logger)
    {
        _champion = champion;
        _logger = logger;
        _trained = new Lazy<(MLContext, ITransformer)>(Train, isThreadSafe: true);
    }

    public RiskAssessment Score(RiskScoringInput input)
    {
        var (mlContext, model) = _trained.Value;

        var installment = LoanApplication.CalculateInstallment(
            input.RequestedAmount, input.AnnualInterestRatePercent, input.TermMonths);

        var dti = input.MonthlyIncome > 0m
            ? decimal.Round((input.ExistingMonthlyDebt + installment) / input.MonthlyIncome, 4, MidpointRounding.AwayFromZero)
            : 999m;
        var incomeMultiple = input.MonthlyIncome > 0m ? input.RequestedAmount / input.MonthlyIncome : 999m;

        var row = new LoanScoringRow
        {
            DebtToIncomeRatio = (float)dti,
            IncomeMultiple = (float)incomeMultiple,
            TermMonths = input.TermMonths,
            MonthlyIncome = (float)input.MonthlyIncome,
            ExistingMonthlyDebt = (float)input.ExistingMonthlyDebt
        };

        using var engine = mlContext.Model.CreatePredictionEngine<LoanScoringRow, LoanScoringPrediction>(model);
        var prediction = engine.Predict(row);

        var score = (int)Math.Round((1 - prediction.Probability) * 100, MidpointRounding.AwayFromZero);

        var reasons = new List<string>
        {
            $"Model temerrüt olasılığını %{prediction.Probability * 100:F1} olarak tahmin etti.",
            $"Girdiler: borç/gelir oranı %{dti * 100:F0}, gelir çarpanı {incomeMultiple:F1}x, " +
            $"vade {input.TermMonths} ay, aylık gelir {input.MonthlyIncome:N0} TL.",
            "ML.NET modeli puan bazında gerekçe ayrıştırmaz (SHAP benzeri analiz kapsam dışı); " +
            "bu satır modelin GÖRDÜĞÜ girdileri şeffaflık için özetler."
        };

        var assessment = RiskAssessment.Create(score, Name, reasons, dti);
        LogChampionChallengerComparison(input, assessment);

        return assessment;
    }

    /// <summary>
    /// Sampiyonu (kural tabanli) AYNI girdiyle cagirir ve iki stratejinin sonucunu
    /// karsilastirarak loglar. Sampiyonun sonucu hicbir sekilde donen degere KARISMAZ —
    /// yalnizca gozlem amaclidir.
    /// </summary>
    private void LogChampionChallengerComparison(RiskScoringInput input, RiskAssessment challenger)
    {
        var championResult = _champion.Score(input);
        var delta = challenger.Score - championResult.Score;

        _logger.LogInformation(
            "Risk skorlama champion/challenger: şampiyon={ChampionStrategy} skor={ChampionScore} not={ChampionGrade}, " +
            "meydan_okuyucu={ChallengerStrategy} skor={ChallengerScore} not={ChallengerGrade}, fark={Delta}",
            championResult.Strategy, championResult.Score, championResult.Grade,
            challenger.Strategy, challenger.Score, challenger.Grade, delta);
    }

    private static (MLContext, ITransformer) Train()
    {
        var mlContext = new MLContext(seed: MlNetTrainingData.Seed);
        var data = mlContext.Data.LoadFromEnumerable(MlNetTrainingData.Generate());

        var pipeline = mlContext.Transforms
            .Concatenate("Features",
                nameof(LoanScoringRow.DebtToIncomeRatio),
                nameof(LoanScoringRow.IncomeMultiple),
                nameof(LoanScoringRow.TermMonths),
                nameof(LoanScoringRow.MonthlyIncome),
                nameof(LoanScoringRow.ExistingMonthlyDebt))
            .Append(mlContext.Transforms.NormalizeMinMax("Features"))
            .Append(mlContext.BinaryClassification.Trainers.SdcaLogisticRegression(
                labelColumnName: "Label", featureColumnName: "Features"));

        var model = pipeline.Fit(data);

        return (mlContext, model);
    }
}
