using BankOps.Shared.Kernel.Primitives;

namespace BankOps.Modules.Identity.Domain;

/// <summary>
/// Uzun omurlu oturum bileti. Access token kisa yasar (dakikalar); kullanicinin her
/// 15 dakikada bir sifre girmemesini bu kayit saglar.
/// <para>
/// <b>KARAR NOTU — token'in KENDISI saklanmaz, SHA-256 ozeti saklanir.</b> Bu tablo bir
/// kimlik bilgisi deposudur: sizmasi halinde ham degerler dogrudan canli oturumlara
/// donusurdu. Sifre hash'inden farkli olarak PBKDF2 gerekmez — token 256 bitlik
/// kriptografik rastgele bir degerdir, sozluk saldirisina konu olamaz; tek ihtiyac
/// tersine cevrilemezliktir.
/// </para>
/// <para>
/// <b>Rotasyon:</b> her yenilemede yeni bir bilet uretilir ve eskisi iptal edilir
/// (<see cref="ReplacedByTokenId"/> zinciri kurar). Boylece calinan bir bilet en fazla
/// bir kez kullanilabilir — ve kullanildiginda mesru kullanicinin bileti gecersizlesecegi
/// icin durum FARK EDILIR.
/// </para>
/// <para>
/// <b>Yeniden kullanim tespiti:</b> zaten iptal edilmis bir bilet sunulursa bu, ya bir
/// tekrar saldirisi ya da bir sizintidir. O anda yapilacak dogru sey tek bileti reddetmek
/// degil, <b>o kullanicinin tum aktif biletlerini iptal etmektir</b>: hangi tarafin
/// saldirgan oldugu bilinemez, bu yuzden iki taraf da yeniden kimlik dogrulamaya zorlanir.
/// </para>
/// </summary>
public sealed class RefreshToken : Entity<Guid>
{
    private RefreshToken() { }

    private RefreshToken(
        Guid id,
        Guid userId,
        string tokenHash,
        DateTimeOffset createdAtUtc,
        DateTimeOffset expiresAtUtc,
        string? createdByIp) : base(id)
    {
        UserId = userId;
        TokenHash = tokenHash;
        CreatedAtUtc = createdAtUtc;
        ExpiresAtUtc = expiresAtUtc;
        CreatedByIp = createdByIp;
    }

    public Guid UserId { get; private set; }

    /// <summary>Ham token DEGIL, SHA-256 ozeti (base64).</summary>
    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset ExpiresAtUtc { get; private set; }

    public string? CreatedByIp { get; private set; }

    public DateTimeOffset? RevokedAtUtc { get; private set; }

    public string? RevokedReason { get; private set; }

    /// <summary>Rotasyon zinciri: bu bileti hangi bilet devraldi.</summary>
    public Guid? ReplacedByTokenId { get; private set; }

    public bool IsExpired(DateTimeOffset nowUtc) => ExpiresAtUtc <= nowUtc;

    public bool IsRevoked => RevokedAtUtc is not null;

    public bool IsActive(DateTimeOffset nowUtc) => !IsRevoked && !IsExpired(nowUtc);

    public static RefreshToken Issue(
        Guid userId,
        string tokenHash,
        DateTimeOffset nowUtc,
        TimeSpan lifetime,
        string? createdByIp) =>
        new(Guid.NewGuid(), userId, tokenHash, nowUtc, nowUtc.Add(lifetime), createdByIp);

    /// <summary>Iptal tekrar edilebilir: ilk iptal zamani ve sebebi KORUNUR.</summary>
    public void Revoke(DateTimeOffset nowUtc, string reason, Guid? replacedByTokenId = null)
    {
        if (IsRevoked) return;

        RevokedAtUtc = nowUtc;
        RevokedReason = reason;
        ReplacedByTokenId = replacedByTokenId;
    }
}

/// <summary>Iptal sebepleri — audit'te ve destek ekraninda okunabilir olmali.</summary>
public static class RefreshTokenRevocationReasons
{
    public const string Rotated = "rotated";

    public const string SignedOut = "signed_out";

    public const string PasswordChanged = "password_changed";

    /// <summary>Admin baskasinin sifresini sifirladi: hesap sahibi degil, baskasi karar verdi.</summary>
    public const string AdminPasswordReset = "admin_password_reset";

    /// <summary>Iptal edilmis bir bilet yeniden sunuldu: tum zincir dusurulur.</summary>
    public const string ReuseDetected = "reuse_detected";
}
