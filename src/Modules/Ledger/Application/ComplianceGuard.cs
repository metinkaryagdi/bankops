using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Kernel.Results;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Application;

/// <summary>
/// Cikis yonlu para hareketlerinde uyum kisitini sorgular.
/// <para>
/// KARAR NOTU (P1.2): README'de "AML taramasi islemi bloke etmez" karari var ve bu karar
/// GECERLIDIR — ama <b>taramaya</b> dairdir. Kural motoru hala tamamen asenkrondur, Ledger
/// event'lerini dinleyerek calisir ve hicbir islemi bekletmez.
/// </para>
/// <para>
/// Burada yapilan sey tarama degil, <b>zaten olusmus ve insan tarafindan <c>Critical</c>
/// olarak siniflanmis bir kaydin durum okumasidir</b> (indeksli tek sorgu). Bir hesapta acik
/// Critical suphe varken paranin cikmasina izin vermek, uyum kuyrugunun anlamini ortadan
/// kaldirirdi. Ayrica demo akisindaki "Yukselt -> hesabi bloke et" adiminin biraktigi
/// bosluğu kapatir: kayit Critical ama freeze henuz uygulanmamis olabilir.
/// </para>
/// <para>
/// Yalnizca CIKIS yonu kisitlanir. Para girisi engellenmez: musterinin parasini alamamak
/// bir uyum tedbiri degil, yeni bir problemdir.
/// </para>
/// </summary>
internal sealed class ComplianceGuard(IComplianceGateway gateway, ILogger<ComplianceGuard> logger)
{
    public const string RestrictedErrorCode = "ledger.compliance_restricted";

    public async Task<Result> EnsureOutgoingAllowedAsync(
        Guid accountId,
        string accountNumber,
        CancellationToken cancellationToken)
    {
        AccountRestrictionInfo restriction;

        try
        {
            var result = await gateway.GetAccountRestrictionAsync(accountId, cancellationToken);
            if (result.IsFailure) return Allow(accountNumber, result.Error.Message);

            restriction = result.Value;
        }
        catch (Exception ex)
        {
            // KARAR NOTU: Uyum sorgusu erisilemezse islem DURDURULMAZ (fail-open).
            // Bu kontrol ikincil bir savunma hattidir; birincil tedbir hesap blokesidir.
            // Uyum altyapisindaki bir arizanin tum giseleri durdurmasi daha buyuk bir zarardir.
            logger.LogError(ex, "Uyum kısıtı sorgulanamadı: {AccountNumber}", accountNumber);
            return Result.Success();
        }

        if (!restriction.HasOpenCase || restriction.HighestSeverity != RiskSeverity.Critical)
            return Result.Success();

        logger.LogWarning(
            "Çıkış işlemi uyum kısıtı nedeniyle reddedildi. Hesap={AccountNumber}, AcikKayit={OpenCaseCount}",
            accountNumber, restriction.OpenCaseCount);

        return Result.Failure(Error.Rule(
            RestrictedErrorCode,
            $"{accountNumber} hesabında açık ve kritik seviyede bir uyum kaydı var; " +
            "çıkış işlemi uyum birimi karar verene kadar yapılamaz."));
    }

    private Result Allow(string accountNumber, string reason)
    {
        logger.LogWarning("Uyum kısıtı okunamadı ({Reason}); işlem devam ediyor: {AccountNumber}", reason, accountNumber);
        return Result.Success();
    }
}
