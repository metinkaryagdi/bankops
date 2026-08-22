using System.Text.Json;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// Marten gibi EF disi bir persistence stack'inin kendi transaction'ina outbox satirini
/// ekleyebilmesi icin uretilen ham SQL komutu. Parametre yer tutucusu <c>?</c>'dir
/// (Marten <c>QueueSqlCommand</c> konvansiyonu).
/// </summary>
public sealed record OutboxSqlCommand(string Sql, object[] Parameters);

/// <summary>
/// Mevcut is birimi (scope) boyunca yayinlanmak istenen integration event'lerin biriktigi yer.
/// <para>
/// Burada hicbir sey veritabanina yazilmaz. Yazma isini, o anda acik olan is transaction'ini
/// yoneten taraf yapar:
/// <list type="bullet">
///   <item>EF modulleri: <see cref="OutboxSaveChangesInterceptor"/> (SaveChanges'in transaction'i)</item>
///   <item>Ledger/Marten: <c>LedgerWorkspace.CommitAsync</c> (Marten oturumunun transaction'i)</item>
///   <item>Hicbiri yoksa: <see cref="IOutboxFlusher"/> — kendi kisa transaction'inda (emniyet subabi)</item>
/// </list>
/// </para>
/// </summary>
public interface IOutboxWriter
{
    bool HasPending { get; }

    void Enqueue(IIntegrationEvent integrationEvent);

    /// <summary>Bekleyenleri bosaltir ve EF entity'si olarak doner.</summary>
    IReadOnlyList<OutboxMessage> DrainPending();

    /// <summary>Bekleyenleri bosaltir ve ham INSERT komutlari olarak doner (Marten yolu).</summary>
    IReadOnlyList<OutboxSqlCommand> DrainAsSqlCommands();

    /// <summary>
    /// Bekleyenleri ATAR. Is islemi basarisiz olduysa (Result.Failure ya da exception)
    /// o islemden dogan olaylarin yayinlanmamasi gerekir — aksi halde "islem olmadi
    /// ama olay yayinlandi" gibi bir hayalet kayit uretilirdi.
    /// </summary>
    int DiscardPending();

    /// <summary>Bosaltilan satirlar kalicilastiktan SONRA cagrilir; dispatcher'i uyandirir.</summary>
    void NotifyPersisted();
}

internal sealed class OutboxWriter(
    IOutboxSignal signal,
    ICurrentUser currentUser,
    IClock clock)
    : IOutboxWriter
{
    private const string InsertSql = $"""
        insert into {OutboxSchema.QualifiedTableName}
            (id, event_type, payload, source_module, correlation_id,
             occurred_at_utc, status, attempt_count, next_attempt_at_utc)
        values (?, ?, ?::jsonb, ?, ?, ?, ?, ?, ?)
        """;

    private readonly List<OutboxMessage> _pending = [];

    public bool HasPending => _pending.Count > 0;

    public void Enqueue(IIntegrationEvent integrationEvent)
    {
        var now = clock.UtcNow;

        _pending.Add(new OutboxMessage
        {
            Id = integrationEvent.EventId,
            EventType = IntegrationEventTypeResolver.NameOf(integrationEvent),
            Payload = JsonSerializer.Serialize(integrationEvent, integrationEvent.GetType(), BankOpsJson.Options),
            SourceModule = integrationEvent.SourceModule,
            CorrelationId = TryReadCorrelationId(),
            OccurredAtUtc = integrationEvent.OccurredAtUtc,
            Status = OutboxMessageStatus.Pending,
            AttemptCount = 0,
            NextAttemptAtUtc = now
        });
    }

    public IReadOnlyList<OutboxMessage> DrainPending()
    {
        if (_pending.Count == 0) return [];

        var drained = _pending.ToArray();
        _pending.Clear();
        return drained;
    }

    public IReadOnlyList<OutboxSqlCommand> DrainAsSqlCommands() =>
        DrainPending()
            .Select(message => new OutboxSqlCommand(InsertSql,
            [
                message.Id,
                message.EventType,
                message.Payload,
                message.SourceModule,
                (object?)message.CorrelationId ?? DBNull.Value,
                message.OccurredAtUtc,
                (int)message.Status,
                message.AttemptCount,
                message.NextAttemptAtUtc
            ]))
            .ToArray();

    public int DiscardPending()
    {
        var discarded = _pending.Count;
        _pending.Clear();
        return discarded;
    }

    public void NotifyPersisted() => signal.Signal();

    /// <summary>
    /// Korelasyon kimligi audit zincirini birbirine baglar. Kullanici baglamı cozulemezse
    /// (ornegin bir job icinde) olayin yayinlanmasi bundan dolayi ENGELLENMEZ.
    /// </summary>
    private string? TryReadCorrelationId()
    {
        try
        {
            return currentUser.CorrelationId;
        }
        catch
        {
            return null;
        }
    }
}
