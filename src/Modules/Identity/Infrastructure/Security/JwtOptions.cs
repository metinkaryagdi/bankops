namespace BankOps.Modules.Identity.Infrastructure.Security;

public sealed class JwtOptions
{
    public const string SectionName = "Jwt";

    public string Issuer { get; set; } = "bankops";

    public string Audience { get; set; } = "bankops-clients";

    /// <summary>HS256 imza anahtari. Uretimde secret store'dan gelir; burada appsettings.</summary>
    public string SigningKey { get; set; } = string.Empty;

    /// <summary>
    /// KARAR NOTU: 480 dakikadan (8 saat) 15 dakikaya cekildi.
    /// <para>
    /// Access token <b>iptal edilemez</b> — imzasi gecerli oldugu surece sunucu onu kabul
    /// eder. Bir kullanicinin rolu degistiginde, hesabi pasife alindiginda ya da token'i
    /// calindiginda 8 saatlik bir bilet, kararin 8 saat boyunca yok sayilmasi demekti.
    /// Kisa omur bu penceredir; kullanicinin her 15 dakikada bir sifre girmemesini ise
    /// <b>iptal edilebilir</b> refresh token saglar. Takas bilincli: iptal edilemezligi
    /// zamanla sinirlamak, iptal edilebilir bir ikinci bilet tutmanin maliyetine degdi.
    /// </para>
    /// </summary>
    public int AccessTokenLifetimeMinutes { get; set; } = 15;

    /// <summary>
    /// Refresh token omru. Bir banka calisaninin vardiyasindan uzun, bir tatilden kisa:
    /// 7 gun sonra yeniden kimlik dogrulamak makul bir istektir.
    /// </summary>
    public int RefreshTokenLifetimeDays { get; set; } = 7;
}
