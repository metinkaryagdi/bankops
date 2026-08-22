using BankOps.Modules.Audit.Domain;
using BankOps.Modules.Audit.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Audit;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Audit.Infrastructure;

/// <summary>
/// Audit kayitlarini hem kalici tabloya hem de ayri bir structured log kanalina yazar.
/// <para>
/// Iki hedefin sebebi farkli: TABLO sorgulanabilir ve kalicidir (denetci "bu hesaba kim
/// dokundu" diye sorar); LOG KANALI ise dis bir SIEM'e akitilabilir ve veritabani
/// erisilemez oldugunda bile kayit birakir.
/// </para>
/// </summary>
internal sealed class AuditRecorder(
    AuditDbContext dbContext,
    ILoggerFactory loggerFactory)
    : IAuditRecorder
{
    /// <summary>Serilog tarafinda bu kategori ayri bir dosya sink'ine yonlendirilir.</summary>
    public const string AuditLogCategory = "BankOps.Audit";

    private readonly ILogger _auditLog = loggerFactory.CreateLogger(AuditLogCategory);

    public async Task RecordAsync(AuditEntry entry, CancellationToken cancellationToken = default)
    {
        dbContext.AuditLog.Add(AuditLogEntry.From(entry));
        await dbContext.SaveChangesAsync(cancellationToken);
        WriteStructuredLog(entry);
    }

    public async Task RecordManyAsync(IEnumerable<AuditEntry> entries, CancellationToken cancellationToken = default)
    {
        var list = entries.ToList();
        if (list.Count == 0) return;

        dbContext.AuditLog.AddRange(list.Select(AuditLogEntry.From));
        await dbContext.SaveChangesAsync(cancellationToken);

        foreach (var entry in list) WriteStructuredLog(entry);
    }

    private void WriteStructuredLog(AuditEntry entry) =>
        _auditLog.LogInformation(
            "AUDIT {Module}/{EventType} {Category} user={UserName} role={Role} branch={BranchId} " +
            "entity={EntityType}:{EntityId} correlation={CorrelationId} summary={Summary}",
            entry.Module, entry.EventType, entry.Category, entry.UserName ?? "-", entry.Role ?? "-",
            entry.BranchId, entry.EntityType ?? "-", entry.EntityId ?? "-",
            entry.CorrelationId ?? "-", entry.Summary ?? "-");
}
