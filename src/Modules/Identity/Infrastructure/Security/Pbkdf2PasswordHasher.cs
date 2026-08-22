using System.Security.Cryptography;
using BankOps.Modules.Identity.Application.Abstractions;

namespace BankOps.Modules.Identity.Infrastructure.Security;

/// <summary>
/// PBKDF2-HMAC-SHA256. Format: <c>{iterations}.{saltBase64}.{hashBase64}</c>.
/// KARAR NOTU: Uretimde Argon2id tercih edilirdi; burada ek bagimlilik getirmemek icin
/// .NET'in yerlesik PBKDF2'si kullanildi (v1 kapsam: uretim seviyesi guvenlik sertlestirmesi haric).
/// </summary>
public sealed class Pbkdf2PasswordHasher : IPasswordHasher
{
    private const int Iterations = 210_000;
    private const int SaltSize = 16;
    private const int KeySize = 32;

    public string Hash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(SaltSize);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, KeySize);
        return $"{Iterations}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
    }

    public bool Verify(string password, string passwordHash)
    {
        var parts = passwordHash.Split('.', 3);
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iterations)) return false;

        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var expected = Convert.FromBase64String(parts[2]);
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
        catch (FormatException)
        {
            return false;
        }
    }
}
