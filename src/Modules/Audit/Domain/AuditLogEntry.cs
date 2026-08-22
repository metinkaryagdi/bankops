using BankOps.Shared.Contracts.Audit;

namespace BankOps.Modules.Audit.Domain;

/// <summary>
/// Degismez denetim kaydi.
/// <para>
/// Bu tipin hicbir davranisi (metodu) yoktur ve OLMAMALIDIR: bir audit kaydi
/// yazildiktan sonra degistirilemez. Guvenlik uygulama katmanindan degil,
/// VERITABANI SEVIYESINDEN gelir — <c>audit.audit_log</c> uzerindeki trigger
/// UPDATE ve DELETE islemlerini exception ile reddeder (bkz. AuditImmutability migration'i).
/// </para>
/// </summary>
public sealed class AuditLogEntry
{
    public long Id { get; private set; }

    public required string Module { get; init; }

    public required AuditCategory Category { get; init; }

    public required string EventType { get; init; }

    public required DateTimeOffset OccurredAtUtc { get; init; }

    public Guid? UserId { get; init; }

    public string? UserName { get; init; }

    public string? Role { get; init; }

    public Guid? BranchId { get; init; }

    public string? EntityType { get; init; }

    public string? EntityId { get; init; }

    public string? DataJson { get; init; }

    public string? CorrelationId { get; init; }

    public string? IpAddress { get; init; }

    public string? Summary { get; init; }

    public static AuditLogEntry From(AuditEntry entry) => new()
    {
        Module = entry.Module,
        Category = entry.Category,
        EventType = entry.EventType,
        OccurredAtUtc = entry.OccurredAtUtc,
        UserId = entry.UserId,
        UserName = entry.UserName,
        Role = entry.Role,
        BranchId = entry.BranchId,
        EntityType = entry.EntityType,
        EntityId = entry.EntityId,
        DataJson = entry.DataJson,
        CorrelationId = entry.CorrelationId,
        IpAddress = entry.IpAddress,
        Summary = entry.Summary
    };
}
