using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Retention;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace BankOps.Modules.Identity.Infrastructure;

/// <summary>
/// Refresh token saklama politikasi.
/// <para>
/// KARAR NOTU: Silme olcutu <b>omrun bitmesi degil, artik hicbir sey ifade etmemesi</b>dir.
/// Suresi dolmus ya da iptal edilmis biletler bir sure daha tutulur (varsayilan 30 gun)
/// cunku <b>yeniden kullanim tespiti onlara bakar</b>: calinan bir bilet sunuldugunda
/// "bu daha once iptal edilmisti" diyebilmek icin satirin hala orada olmasi gerekir.
/// Erken silmek, saldiriyi "hic gorulmemis bir bilet" gibi gostererek tespiti KORLESTIRIR —
/// AML gozlem penceresiyle ayni yanlis.
/// </para>
/// <para>
/// Aktif biletlere dokunulmaz; onlar zaten suresi dolunca bu kumeye girer.
/// </para>
/// </summary>
internal sealed class RefreshTokenRetentionPolicy(
    IdentityDbContext dbContext,
    IConfiguration configuration) : IRetentionPolicy
{
    public const string RetentionDaysKey = "BankOps:Identity:RefreshTokenRetentionDays";

    public string Name => $"{IdentityDbContext.Schema}.refresh_tokens";

    public int RetentionDays => configuration.GetValue(RetentionDaysKey, 30);

    public async Task<RetentionOutcome> ApplyAsync(
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (RetentionDays <= 0)
            return RetentionOutcome.Skipped(Name, "Saklama süresi 0 veya negatif: temizlik kapalı.");

        var cutoff = nowUtc.AddDays(-RetentionDays);

        // Silinebilir olmak icin IKI kosul: artik kullanilamaz olmali (suresi dolmus ya da
        // iptal edilmis) VE tespit penceresinin disinda kalmis olmali.
        var removed = await dbContext.RefreshTokens
            .Where(token => token.ExpiresAtUtc < cutoff
                            && (token.RevokedAtUtc == null || token.RevokedAtUtc < cutoff))
            .ExecuteDeleteAsync(cancellationToken);

        var active = await dbContext.RefreshTokens
            .CountAsync(token => token.RevokedAtUtc == null && token.ExpiresAtUtc > nowUtc, cancellationToken);

        return new RetentionOutcome(
            Name,
            removed,
            $"{removed} kullanılamaz oturum bileti silindi ({RetentionDays} günden eski). " +
            $"Aktif {active} bilet ve tespit penceresindeki iptaller KORUNDU.");
    }
}
