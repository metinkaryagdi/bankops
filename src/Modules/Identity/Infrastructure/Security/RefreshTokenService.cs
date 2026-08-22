using System.Security.Cryptography;
using System.Text;
using BankOps.Modules.Identity.Application.Abstractions;
using Microsoft.Extensions.Options;

namespace BankOps.Modules.Identity.Infrastructure.Security;

/// <summary>
/// Refresh token uretimi ve ozetleme.
/// <para>
/// Token 256 bitlik kriptografik rastgele bir degerdir ve base64url ile tasinir.
/// Ozet SHA-256'dir: token yuksek entropili oldugu icin sozluk saldirisina konu olamaz,
/// bu yuzden PBKDF2 gibi yavaslatilmis bir turev fonksiyonuna gerek yoktur — sifrelerden
/// ayrilan nokta tam olarak budur.
/// </para>
/// </summary>
internal sealed class RefreshTokenService(IOptions<JwtOptions> options) : IRefreshTokenService
{
    private const int TokenBytes = 32;

    public TimeSpan Lifetime => TimeSpan.FromDays(Math.Max(1, options.Value.RefreshTokenLifetimeDays));

    public string GenerateToken() =>
        Base64UrlEncode(RandomNumberGenerator.GetBytes(TokenBytes));

    public string Hash(string token) =>
        Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
