namespace BankOps.Modules.Identity.Application.Abstractions;

/// <summary>
/// Refresh token uretimi ve ozetleme. Application katmani <c>System.Security.Cryptography</c>
/// tanimaz; nasil uretildigi bir altyapi detayidir.
/// </summary>
public interface IRefreshTokenService
{
    TimeSpan Lifetime { get; }

    /// <summary>Kriptografik rastgele, tek kullanimlik bilet. YALNIZCA istemciye doner.</summary>
    string GenerateToken();

    /// <summary>Veritabaninda saklanacak geri donusumsuz ozet.</summary>
    string Hash(string token);
}
