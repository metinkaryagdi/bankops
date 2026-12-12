using BankOps.Shared.Contracts.Compliance;

namespace BankOps.Modules.Compliance.Domain.Rules;

/// <summary>Kuralin degerlendirdigi baglam: tetikleyen islem + ayni hesabin yakin gecmisi.</summary>
public sealed record AmlEvaluationContext(
    TransactionObservation Trigger,
    IReadOnlyList<TransactionObservation> AccountHistory,
    AmlRuleOptions Options,
    DateTimeOffset NowUtc);

public sealed record AmlFinding(
    string RuleCode,
    string RuleName,
    RiskSeverity Severity,
    string Description);

/// <summary>
/// Tek bir AML kurali. Kurallar birbirinden bagimsizdir ve TESTLENEBILIR saf fonksiyonlardir:
/// ayni girdi her zaman ayni bulguyu uretir. Yeni kural eklemek = yeni sinif + DI kaydi.
/// </summary>
public interface IAmlRule
{
    string Code { get; }

    string Name { get; }

    AmlFinding? Evaluate(AmlEvaluationContext context);
}

/// <summary>Kural esikleri konfigurasyondan gelir; kod degistirmeden ayarlanabilir.</summary>
public sealed class AmlRuleOptions
{
    public const string SectionName = "BankOps:Aml";

    /// <summary>
    /// Kural degerlendirmesi icin geriye bakilan pencere (gun).
    /// <para>
    /// Bu deger ayni zamanda gozlem tablosunun saklama ALT SINIRIDIR: pencerenin icinden
    /// satir silmek kurallari sessizce korlestirir (bkz. <c>ComplianceRetentionPolicy</c>).
    /// </para>
    /// </summary>
    public int HistoryWindowDays { get; set; } = 30;

    /// <summary>Gunluk toplam para cikisi bu tutari asarsa bayrak kalkar.</summary>
    public decimal DailyOutgoingLimit { get; set; } = 250_000m;

    /// <summary>Hiz kontrolu penceresi.</summary>
    public int VelocityWindowMinutes { get; set; } = 10;

    /// <summary>Pencere icinde bu sayida ve uzeri islem supheli sayilir.</summary>
    public int VelocityThresholdCount { get; set; } = 5;

    /// <summary>Yuvarlak tutar suphesi bu tutardan itibaren degerlendirilir.</summary>
    public decimal RoundAmountMinimum { get; set; } = 10_000m;

    /// <summary>Yuvarlaklik adimi (ornegin 10.000'in tam katlari).</summary>
    public decimal RoundAmountStep { get; set; } = 10_000m;

    /// <summary>Esik alti bolme (structuring) suphesi icin ust sinir.</summary>
    public decimal StructuringCeiling { get; set; } = 10_000m;

    /// <summary>Ust sinirin bu kadar altindaki islemler "esige yakin" sayilir.</summary>
    public decimal StructuringProximity { get; set; } = 1_000m;

    public int StructuringWindowHours { get; set; } = 24;

    public int StructuringThresholdCount { get; set; } = 3;
}

/// <summary>Gunluk cikis limiti asimi.</summary>
public sealed class DailyOutgoingLimitRule : IAmlRule
{
    public string Code => "AML.DAILY_LIMIT";

    public string Name => "Günlük çıkış limiti aşımı";

    public AmlFinding? Evaluate(AmlEvaluationContext context)
    {
        if (!context.Trigger.IsOutgoing) return null;

        var dailyTotal = context.AccountHistory
            .Where(o => o.IsOutgoing && o.BusinessDate == context.Trigger.BusinessDate)
            .Sum(o => o.Amount);

        if (dailyTotal <= context.Options.DailyOutgoingLimit) return null;

        var severity = dailyTotal > context.Options.DailyOutgoingLimit * 3m
            ? RiskSeverity.High
            : RiskSeverity.Medium;

        return new AmlFinding(
            Code, Name, severity,
            $"{context.Trigger.BusinessDate:yyyy-MM-dd} tarihinde toplam {dailyTotal:N2} {context.Trigger.Currency} " +
            $"çıkış yapıldı; günlük limit {context.Options.DailyOutgoingLimit:N2}.");
    }
}

/// <summary>Kisa surede cok sayida islem (hiz kontrolu).</summary>
public sealed class TransactionVelocityRule : IAmlRule
{
    public string Code => "AML.VELOCITY";

    public string Name => "Kısa sürede çok sayıda işlem";

    public AmlFinding? Evaluate(AmlEvaluationContext context)
    {
        var windowStart = context.Trigger.OccurredAtUtc.AddMinutes(-context.Options.VelocityWindowMinutes);

        var countInWindow = context.AccountHistory
            .Count(o => o.OccurredAtUtc >= windowStart && o.OccurredAtUtc <= context.Trigger.OccurredAtUtc);

        if (countInWindow < context.Options.VelocityThresholdCount) return null;

        return new AmlFinding(
            Code, Name, RiskSeverity.Medium,
            $"Son {context.Options.VelocityWindowMinutes} dakikada {countInWindow} işlem gerçekleşti " +
            $"(eşik: {context.Options.VelocityThresholdCount}).");
    }
}

/// <summary>
/// Yuvarlak tutar deseni. Tek basina sucu isaret etmez ama diger sinyallerle
/// birlestiginde anlamlidir; bu yuzden dusuk siddetle isaretlenir.
/// </summary>
public sealed class RoundAmountRule : IAmlRule
{
    public string Code => "AML.ROUND_AMOUNT";

    public string Name => "Yuvarlak tutar deseni";

    public AmlFinding? Evaluate(AmlEvaluationContext context)
    {
        var amount = context.Trigger.Amount;
        var options = context.Options;

        if (amount < options.RoundAmountMinimum) return null;
        if (options.RoundAmountStep <= 0m || amount % options.RoundAmountStep != 0m) return null;

        return new AmlFinding(
            Code, Name, RiskSeverity.Low,
            $"{amount:N2} {context.Trigger.Currency} tutarı {options.RoundAmountStep:N0} katlarına birebir uyuyor.");
    }
}

/// <summary>
/// Esik alti bolme (structuring): bildirim esiginin hemen altinda tekrarlayan islemler.
/// Klasik bir kacinma desenidir, bu yuzden yuksek siddetle isaretlenir.
/// </summary>
public sealed class StructuringRule : IAmlRule
{
    public string Code => "AML.STRUCTURING";

    public string Name => "Eşik altı bölme şüphesi";

    public AmlFinding? Evaluate(AmlEvaluationContext context)
    {
        var options = context.Options;
        var lowerBound = options.StructuringCeiling - options.StructuringProximity;
        var windowStart = context.Trigger.OccurredAtUtc.AddHours(-options.StructuringWindowHours);

        var nearThresholdCount = context.AccountHistory.Count(o =>
            o.IsOutgoing &&
            o.OccurredAtUtc >= windowStart &&
            o.Amount >= lowerBound &&
            o.Amount < options.StructuringCeiling);

        if (nearThresholdCount < options.StructuringThresholdCount) return null;

        return new AmlFinding(
            Code, Name, RiskSeverity.High,
            $"Son {options.StructuringWindowHours} saatte {options.StructuringCeiling:N0} eşiğinin hemen altında " +
            $"{nearThresholdCount} işlem yapıldı ({lowerBound:N0}-{options.StructuringCeiling:N0} aralığı).");
    }
}
