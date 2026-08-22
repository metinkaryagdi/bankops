namespace BankOps.Shared.Contracts.Audit;

/// <summary>
/// Degistirilemez audit kaydi yazma yuzeyi. Audit modulu bu arayuzu implemente eder;
/// hicbir modul audit tablosuna dogrudan yazmaz/okumaz.
/// Kayitlar append-only'dir (DB seviyesinde trigger ile UPDATE/DELETE engellenir).
/// </summary>
public interface IAuditRecorder
{
    Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken = default);

    Task RecordManyAsync(IEnumerable<AuditEntry> entries, CancellationToken cancellationToken = default);
}

public enum AuditCategory
{
    /// <summary>Kullanicinin tetikledigi API aksiyonu (controller seviyesinde).</summary>
    UserAction = 0,

    /// <summary>Domain/integration event (sistemin kendi urettigi olgu).</summary>
    DomainEvent = 1,

    /// <summary>Batch/job aksiyonu.</summary>
    SystemJob = 2,

    /// <summary>Yetkisiz erisim denemesi, kural ihlali.</summary>
    SecurityEvent = 3
}

public sealed record AuditEntry
{
    public required string Module { get; init; }

    public required AuditCategory Category { get; init; }

    /// <summary>Ornek: <c>Ledger.FundsDeposited</c>, <c>Approval.RequestApproved</c>.</summary>
    public required string EventType { get; init; }

    public required DateTimeOffset OccurredAtUtc { get; init; }

    public Guid? UserId { get; init; }

    public string? UserName { get; init; }

    public string? Role { get; init; }

    public Guid? BranchId { get; init; }

    public string? EntityType { get; init; }

    public string? EntityId { get; init; }

    /// <summary>Olayin serilestirilmis govdesi. PII maskeleme cagiranin sorumlulugundadir.</summary>
    public string? DataJson { get; init; }

    public string? CorrelationId { get; init; }

    public string? IpAddress { get; init; }

    public string? Summary { get; init; }
}
