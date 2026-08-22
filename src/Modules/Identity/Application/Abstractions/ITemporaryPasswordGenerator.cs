namespace BankOps.Modules.Identity.Application.Abstractions;

/// <summary>
/// Admin sifre sifirlamasinda kullanilan geçici sifreyi uretir. Application katmani
/// <c>System.Security.Cryptography</c> tanimaz; nasil uretildigi bir altyapi detayidir.
/// </summary>
public interface ITemporaryPasswordGenerator
{
    /// <summary>Duz metin geçici sifre. YALNIZCA cagiran tarafindan bir kez gorulur, saklanmaz.</summary>
    string Generate();
}
