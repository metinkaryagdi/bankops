using Npgsql;

namespace BankOps.Modules.Ledger.Infrastructure;

public interface IAccountNumberGenerator
{
    Task<string> NextAsync(Guid branchId, CancellationToken cancellationToken = default);
}

/// <summary>Ledger'in Marten disinda kalan tek altyapi ihtiyaci: numarator baglantisi.</summary>
internal sealed record LedgerConnection(string ConnectionString);

/// <summary>
/// Format: <c>TR{sube kisa kodu 4}{sira 8}</c> — ornek <c>TR104200000017</c>.
/// <para>
/// KARAR NOTU: Sira numarasi PostgreSQL <c>SEQUENCE</c>'inden alinir. Onceki surum
/// projeksiyon uzerinden sayim yapip benzersizlik deniyordu; iki gise ayni anda hesap acinca
/// ayni sayimi gorup ayni numarayi uretebiliyordu (sinirli yeniden deneme ve son care olarak
/// RASTGELE bir numara vardi — yani format garantisi de kayboluyordu). Sequence bu yarisi
/// veritabani seviyesinde bitirir; rastgele fallback kaldirildi.
/// </para>
/// <para>
/// <c>nextval</c> BILINCLI OLARAK Marten transaction'inin DISINDA, kendi baglantisinda
/// calistirilir. Sequence'ler zaten transaction'a tabi degildir: geri alinan bir islem
/// numarayi iade etmez. Bu, numarada bosluk birakir ama <b>tekrar</b> birakmaz —
/// hesap numarasi icin dogru olan takas budur.
/// </para>
/// </summary>
internal sealed class AccountNumberGenerator(LedgerConnection connection) : IAccountNumberGenerator
{
    public const string SequenceName = "ledger.account_number_seq";

    /// <summary>Sequence'i olusturur. Marten'in sema yonetimi bu nesneyi tanimadigi icin acikca kurulur.</summary>
    public const string CreateSequenceSql = $"""
        create schema if not exists ledger;
        create sequence if not exists {SequenceName} as bigint start with 1 increment by 1 no cycle;
        """;

    public async Task<string> NextAsync(Guid branchId, CancellationToken cancellationToken = default)
    {
        var branchShort = Math.Abs(branchId.GetHashCode() % 10_000);
        var sequence = await NextSequenceValueAsync(cancellationToken);

        return $"TR{branchShort:D4}{sequence:D8}";
    }

    private async Task<long> NextSequenceValueAsync(CancellationToken cancellationToken)
    {
        await using var dbConnection = new NpgsqlConnection(connection.ConnectionString);
        await dbConnection.OpenAsync(cancellationToken);

        await using var command = new NpgsqlCommand($"select nextval('{SequenceName}')", dbConnection);
        var value = await command.ExecuteScalarAsync(cancellationToken);

        return Convert.ToInt64(value);
    }
}
