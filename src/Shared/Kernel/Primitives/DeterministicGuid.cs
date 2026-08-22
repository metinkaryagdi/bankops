using System.Security.Cryptography;
using System.Text;

namespace BankOps.Shared.Kernel.Primitives;

/// <summary>
/// Ayni girdiden daima ayni GUID'i uretir (RFC 4122 v5 benzeri, SHA-256 tabanli).
/// <para>
/// Idempotency icin kritik: tekrar eden bir istek ayni <c>TransactionId</c>'yi uretmelidir ki
/// yarisan iki istekten kaybeden taraf, kazananin urettigi kimligi dondurebilsin.
/// </para>
/// </summary>
public static class DeterministicGuid
{
    public static Guid From(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        var bytes = new byte[16];
        Array.Copy(hash, bytes, 16);

        // RFC 4122 surum (5) ve varyant bitlerini isaretle.
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);

        // bigEndian: true — .NET'in varsayilan little-endian yorumu surum/varyant bitlerini
        // yanlis konuma tasirdi; boylece uretilen deger gercekten RFC 4122 uyumlu olur.
        return new Guid(bytes, bigEndian: true);
    }

    public static Guid From(string @namespace, string value) => From($"{@namespace}:{value}");
}
