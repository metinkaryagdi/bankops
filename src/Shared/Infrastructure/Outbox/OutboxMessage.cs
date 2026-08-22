namespace BankOps.Shared.Infrastructure.Outbox;

public enum OutboxMessageStatus
{
    /// <summary>Yayinlanmayi bekliyor (veya bir sonraki denemeyi).</summary>
    Pending = 0,

    /// <summary>Tum tuketicilere basariyla teslim edildi.</summary>
    Processed = 1,

    /// <summary>Deneme hakki tukendi; elle mudahale gerekir (dead letter).</summary>
    Abandoned = 2
}

/// <summary>
/// Outbox satiri. Integration event'in KENDISI degil, seri hale getirilmis hali —
/// bu sayede outbox tablosu hicbir modulun tipini tanimadan calisir.
/// <para>
/// Satir, olayi ureten is islemiyle AYNI PostgreSQL transaction'inda yazilir:
/// "kayit gerceklesti ama event kayboldu" durumu yapisal olarak imkansizdir.
/// Teslim garantisi "en az bir kez"dir — tuketiciler idempotent olmak zorundadir.
/// </para>
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; set; }

    /// <summary>Veritabani tarafindan uretilen monoton sira (identity). Yayinlama sirasini belirler.</summary>
    public long Sequence { get; set; }

    /// <summary>Integration event tipinin tam adi (<see cref="Type.FullName"/>).</summary>
    public string EventType { get; set; } = string.Empty;

    public string Payload { get; set; } = string.Empty;

    public string SourceModule { get; set; } = string.Empty;

    /// <summary>Olayi ureten istegin/job'in korelasyon kimligi — audit zinciri kopmasin diye tasinir.</summary>
    public string? CorrelationId { get; set; }

    public DateTimeOffset OccurredAtUtc { get; set; }

    public OutboxMessageStatus Status { get; set; }

    public int AttemptCount { get; set; }

    /// <summary>Ustel geri cekilme: bir sonraki denemenin en erken zamani.</summary>
    public DateTimeOffset NextAttemptAtUtc { get; set; }

    public DateTimeOffset? ProcessedAtUtc { get; set; }

    public string? LastError { get; set; }
}

/// <summary>Outbox'in fiziksel yerlesimi. Modul basina degil, TEK paylasilan schema.</summary>
public static class OutboxSchema
{
    public const string SchemaName = "outbox";

    public const string TableName = "outbox_messages";

    public const string QualifiedTableName = $"{SchemaName}.{TableName}";
}
