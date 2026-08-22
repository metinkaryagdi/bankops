using BankOps.Modules.Compliance.Domain.Rules;
using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Retention;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace BankOps.Modules.Compliance.Infrastructure;

/// <summary>
/// Islem gozlemi saklama politikasi.
/// <para>
/// KARAR NOTU: Burada temizligin bir <b>alt siniri</b> vardir ve bu sinir asilamaz.
/// Gozlemler yalnizca bir arsiv degil, AML kural motorunun girdisidir: "gunluk toplam",
/// "son 10 dakikadaki islem sayisi" ve "esik alti bolme" kurallari geriye bakan bir
/// pencere kullanir. Bu pencerenin icinden satir silmek tabloyu kucultmez, kurallari
/// SESSIZCE korlestirir — dun tetiklenecek bir bulgu bugun tetiklenmez ve kimse fark etmez.
/// Bu yuzden saklama suresi pencereden kisa ayarlanirsa politika CALISMAZ; sessizce
/// yanlis is yapmaktansa acikca atlamak dogrudur.
/// </para>
/// <para>
/// Ikinci koruma: acik bir suphe kaydinin dayandigi islemin gozlemi silinmez. Inceleme
/// suren bir dosyanin delili, uzerinde calisilirken ortadan kalkmamalidir.
/// </para>
/// </summary>
internal sealed class ComplianceRetentionPolicy(
    ComplianceDbContext dbContext,
    IOptions<AmlRuleOptions> amlOptions,
    IConfiguration configuration) : IRetentionPolicy
{
    public const string RetentionDaysKey = "BankOps:Compliance:ObservationRetentionDays";

    /// <summary>Kural motorunun geriye baktigi pencere — saklama bunun altina inemez.</summary>
    public int MinimumRetentionDays => amlOptions.Value.HistoryWindowDays;

    public string Name => $"{ComplianceDbContext.Schema}.transaction_observations";

    public int RetentionDays => configuration.GetValue(RetentionDaysKey, 365);

    public async Task<RetentionOutcome> ApplyAsync(
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (RetentionDays <= 0)
            return RetentionOutcome.Skipped(Name, "Saklama suresi 0 veya negatif: temizlik kapali.");

        if (RetentionDays < MinimumRetentionDays)
        {
            return RetentionOutcome.Skipped(
                Name,
                $"ATLANDI: saklama suresi ({RetentionDays} gun) kural motorunun " +
                $"gecmis penceresinden ({MinimumRetentionDays} gun) kisa. Temizlik AML kurallarini korlestirirdi.");
        }

        var cutoff = nowUtc.AddDays(-RetentionDays);

        // Acik dosyalarin dayandigi islemler dokunulmazdir.
        var protectedTransactions = dbContext.Cases
            .Where(c => c.TransactionId != null
                        && (c.Status == ComplianceCaseStatus.Open
                            || c.Status == ComplianceCaseStatus.UnderReview
                            || c.Status == ComplianceCaseStatus.PendingRelease))
            .Select(c => c.TransactionId!.Value);

        var removed = await dbContext.Observations
            .Where(o => o.OccurredAtUtc < cutoff && !protectedTransactions.Contains(o.TransactionId))
            .ExecuteDeleteAsync(cancellationToken);

        return new RetentionOutcome(
            Name,
            removed,
            $"{removed} gozlem silindi ({RetentionDays} gunden eski). " +
            $"Kural penceresi {MinimumRetentionDays} gun; acik dosyalarin islemleri KORUNDU.");
    }
}
