using BankOps.Shared.Kernel.Primitives;

namespace BankOps.Modules.Loan.Domain;

/// <summary>
/// Risk skoru sonucu. Skorun yaninda GEREKCELERI de tasir — bir kredi kararinin
/// neden verildigi denetlenebilir olmalidir ("aciklanabilirlik").
/// </summary>
public sealed class RiskAssessment : ValueObject
{
    public const int MinScore = 0;
    public const int MaxScore = 100;

    /// <summary>Bu esigin altindaki basvurular otomatik reddedilir.</summary>
    public const int AutoRejectThreshold = 40;

    private RiskAssessment(int score, string grade, string strategy, IReadOnlyList<string> reasons, decimal debtToIncomeRatio)
    {
        Score = score;
        Grade = grade;
        Strategy = strategy;
        Reasons = reasons;
        DebtToIncomeRatio = debtToIncomeRatio;
    }

    public int Score { get; }

    /// <summary>A (en iyi) ... E (en riskli).</summary>
    public string Grade { get; }

    public string Strategy { get; }

    public IReadOnlyList<string> Reasons { get; }

    /// <summary>Borc/gelir orani — mevcut borclar + yeni taksit / aylik gelir.</summary>
    public decimal DebtToIncomeRatio { get; }

    public bool IsAutoReject => Score < AutoRejectThreshold;

    public static RiskAssessment Create(
        int rawScore,
        string strategy,
        IReadOnlyList<string> reasons,
        decimal debtToIncomeRatio)
    {
        var score = Math.Clamp(rawScore, MinScore, MaxScore);
        return new RiskAssessment(score, GradeFor(score), strategy, reasons, debtToIncomeRatio);
    }

    public static string GradeFor(int score) => score switch
    {
        >= 85 => "A",
        >= 70 => "B",
        >= 55 => "C",
        >= 40 => "D",
        _ => "E"
    };

    protected override IEnumerable<object?> GetEqualityComponents()
    {
        yield return Score;
        yield return Grade;
        yield return Strategy;
        yield return DebtToIncomeRatio;
    }
}
