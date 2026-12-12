using System.Globalization;
using System.Text;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Shared.Infrastructure.Web;

/// <summary>
/// Keyset (cursor) sayfalamanin ortak imleç kodlamasi.
/// <para>
/// <b>KARAR NOTU — neden offset (<c>skip</c>) degil keyset?</b> Denetim izi ve ekstre gibi
/// listeler <i>yazilmaya devam ederken</i> okunur. <c>OFFSET</c> ile ikinci sayfa istendiginde
/// araya giren yeni kayitlar tum pencereyi kaydirir: kullanici bazi satirlari <b>iki kez</b>
/// gorur, bazilarini <b>hic gormez</b>. Denetim izinde bu bir rahatsizlik degil, dogruluk
/// sorunudur. Keyset "son gordugun satirdan devam et" der; araya kayit girmesi sayfayi bozmaz.
/// Ek olarak <c>OFFSET n</c> veritabanina n satiri okuyup ATTIRIR — maliyet sayfa numarasiyla
/// buyur, keyset'te sabit kalir.
/// </para>
/// <para>
/// Imleç <b>opak</b>tir: base64url ile kodlanir ve bir surum onekı tasir. Sebep sozdizimsel
/// suslemek degil, <i>sozlesmeyi korumak</i>: istemci imlecin icini okuyup kendi degerini
/// uretmeye baslarsa siralama anahtarini degistirmek geriye donuk uyumsuz bir degisikliğe
/// donusur. Surum oneki de eski bir imlecin yeni bir formatta <b>sessizce yanlis sayfa</b>
/// dondurmesini engeller — hata vermek, yanlis veri vermekten iyidir.
/// </para>
/// </summary>
public static class KeysetCursor
{
    /// <summary>Stabil hata kodu — bozuk/eski imlec icin.</summary>
    public const string InvalidCursorCode = "api.cursor.invalid";

    private const string Version = "bo1";

    private const char Separator = '|';

    public static readonly Error InvalidCursor = Error.Validation(
        InvalidCursorCode,
        "Sayfalama imleci geçersiz. İmleç sunucudan alınan 'nextCursor' değeri olmalıdır.");

    public static string Encode(params string[] parts)
    {
        var payload = string.Join(Separator, [Version, .. parts]);
        return Base64UrlEncode(Encoding.UTF8.GetBytes(payload));
    }

    public static string EncodeLong(long value) =>
        Encode(value.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Imleci coz. Bos/atlanmis imlec GECERLIDIR (ilk sayfa demektir); yalnizca bozuk bir
    /// imlec hata uretir.
    /// </summary>
    public static bool TryDecode(string? cursor, int expectedPartCount, out string[] parts)
    {
        parts = [];

        if (string.IsNullOrWhiteSpace(cursor)) return false;

        try
        {
            var payload = Encoding.UTF8.GetString(Base64UrlDecode(cursor));
            var segments = payload.Split(Separator);

            if (segments.Length != expectedPartCount + 1) return false;
            if (!string.Equals(segments[0], Version, StringComparison.Ordinal)) return false;

            parts = segments[1..];
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }

    public static bool TryDecodeLong(string? cursor, out long value)
    {
        value = 0;

        return TryDecode(cursor, 1, out var parts)
               && long.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
    }

    public static bool TryDecodeTimestampAndId(string? cursor, out DateTimeOffset timestamp, out Guid id)
    {
        timestamp = default;
        id = default;

        return TryDecode(cursor, 2, out var parts)
               && DateTimeOffset.TryParse(parts[0], CultureInfo.InvariantCulture,
                   DateTimeStyles.RoundtripKind, out timestamp)
               && Guid.TryParse(parts[1], out id);
    }

    public static string EncodeTimestampAndId(DateTimeOffset timestamp, Guid id) =>
        Encode(timestamp.ToString("O", CultureInfo.InvariantCulture), id.ToString("D"));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var normalized = value.Replace('-', '+').Replace('_', '/');
        var padding = (4 - (normalized.Length % 4)) % 4;

        return Convert.FromBase64String(normalized + new string('=', padding));
    }
}

/// <summary>
/// Keyset sayfalanmis liste yaniti.
/// <para>
/// <c>NextCursor</c> null ise sayfa sonudur. Toplam sayi <b>bilincli olarak yok</b>:
/// keyset'in butun amaci tabloyu bastan sona saymamaktir; <c>COUNT(*)</c> eklemek
/// kazanilan maliyeti geri verirdi.
/// </para>
/// </summary>
public sealed record CursorPage<T>(IReadOnlyList<T> Items, string? NextCursor)
{
    public bool HasMore => NextCursor is not null;
}
