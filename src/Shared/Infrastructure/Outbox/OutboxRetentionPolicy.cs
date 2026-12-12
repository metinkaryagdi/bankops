using BankOps.Shared.Contracts.Retention;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// Islenmis outbox mesajlarini temizler.
/// <para>
/// KARAR NOTU: Yalnizca <see cref="OutboxMessageStatus.Processed"/> satirlar silinir.
/// <b>Dead letter'lar (<see cref="OutboxMessageStatus.Abandoned"/>) ve bekleyenler ASLA
/// silinmez</b> — teslim edilememis bir olay, temizlik yuzunden sessizce yok olursa
/// outbox'in butun varlik sebebi ("olay hicbir kosulda kaybolmaz") cokerdi. Temizligin
/// hedefi tam tersi: gurultuyu kaldirip GERCEK arizayi gorunur birakmak.
/// </para>
/// </summary>
internal sealed class OutboxRetentionPolicy(
    OutboxDbContext dbContext,
    IOptions<OutboxOptions> options) : IRetentionPolicy
{
    public string Name => OutboxSchema.QualifiedTableName;

    public int RetentionDays => options.Value.ProcessedRetentionDays;

    public async Task<RetentionOutcome> ApplyAsync(
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (RetentionDays <= 0)
            return RetentionOutcome.Skipped(Name, "Saklama süresi 0 veya negatif: temizlik kapalı.");

        var cutoff = nowUtc.AddDays(-RetentionDays);

        var removed = await dbContext.Messages
            .Where(message => message.Status == OutboxMessageStatus.Processed
                              && message.ProcessedAtUtc != null
                              && message.ProcessedAtUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var abandoned = await dbContext.Messages
            .CountAsync(message => message.Status == OutboxMessageStatus.Abandoned, cancellationToken);

        return new RetentionOutcome(
            Name,
            removed,
            $"{removed} işlenmiş mesaj silindi ({RetentionDays} günden eski). " +
            $"Teslim edilemeyen {abandoned} mesaj KORUNDU.");
    }
}
