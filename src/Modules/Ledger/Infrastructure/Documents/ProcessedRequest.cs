namespace BankOps.Modules.Ledger.Infrastructure.Documents;

/// <summary>
/// IDEMPOTENCY KAYDI. Her para hareketi komutu bir <c>RequestId</c> tasir; bu belge
/// o kimligin daha once islenip islenmedigini soyler.
/// <para>
/// Belge kimligi dogrudan <c>RequestId</c>'dir — PostgreSQL primary key'i sayesinde
/// ayni anda gelen iki istekten yalnizca biri yazabilir; digeri catisma alir ve
/// kayitli sonucu doner. Yani tekrar eden istek YENI EVENT URETMEZ.
/// </para>
/// </summary>
public sealed class ProcessedRequest
{
    /// <summary>Cagiranin urettigi idempotency anahtari.</summary>
    public string Id { get; set; } = string.Empty;

    public string CommandType { get; set; } = string.Empty;

    public Guid TransactionId { get; set; }

    public Guid? PrimaryAccountId { get; set; }

    public string? ResultSummary { get; set; }

    public DateTimeOffset ProcessedAtUtc { get; set; }
}
