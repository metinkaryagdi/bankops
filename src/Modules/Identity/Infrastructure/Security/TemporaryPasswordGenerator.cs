using System.Security.Cryptography;
using BankOps.Modules.Identity.Application.Abstractions;

namespace BankOps.Modules.Identity.Infrastructure.Security;

/// <summary>
/// Kriptografik rastgele geçici sifre uretir (admin sifre sifirlamasi icin).
/// <para>
/// Karisik karakter kumesinden secilen 0/O, 1/l/I gibi cifti KASITLI olarak DISLANIR:
/// bu sifre telefonda ya da kagit uzerinde bir operatorden digerine aktarilabilir, okuma
/// hatasi kullaniciyi ilk giriste kilitleme sinirina yaklastirir.
/// </para>
/// </summary>
internal sealed class TemporaryPasswordGenerator : ITemporaryPasswordGenerator
{
    private const string Charset = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789!@#$%";
    private const int Length = 12;

    public string Generate()
    {
        Span<char> buffer = stackalloc char[Length];

        for (var i = 0; i < Length; i++)
        {
            buffer[i] = Charset[RandomNumberGenerator.GetInt32(Charset.Length)];
        }

        return new string(buffer);
    }
}
