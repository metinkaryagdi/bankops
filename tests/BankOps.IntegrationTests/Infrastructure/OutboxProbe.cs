using BankOps.Shared.Infrastructure.Outbox;
using BankOps.Shared.Kernel.Events;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.IntegrationTests.Infrastructure;

/// <summary>Testlerin outbox tablosuna dogrudan bakabilmesi icin ince yardimci.</summary>
public sealed class OutboxProbe(BankOpsApiFactory factory)
{
    public async Task<OutboxMessage?> FindAsync(Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();

        return await dbContext.Messages.AsNoTracking()
            .FirstOrDefaultAsync(message => message.Id == messageId);
    }

    public async Task<IReadOnlyList<OutboxMessage>> ForEventTypeAsync(Type eventType)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
        var typeName = eventType.FullName!;

        return await dbContext.Messages.AsNoTracking()
            .Where(message => message.EventType == typeName)
            .OrderBy(message => message.Sequence)
            .ToListAsync();
    }

    /// <summary>Bir olayi dogrudan outbox'a yazar (is akisini calistirmadan dispatcher'i denemek icin).</summary>
    public async Task<Guid> EnqueueAsync(IIntegrationEvent integrationEvent)
    {
        await using var scope = factory.Services.CreateAsyncScope();

        var writer = scope.ServiceProvider.GetRequiredService<IOutboxWriter>();
        var flusher = scope.ServiceProvider.GetRequiredService<IOutboxFlusher>();

        writer.Enqueue(integrationEvent);
        await flusher.FlushAsync();

        return integrationEvent.EventId;
    }

    /// <summary>
    /// Ham satir ekler. Tipi cozulemeyen mesaj senaryosu icin gerekli: normal yoldan
    /// yazilsaydi dispatcher tipi bozmaya firsat kalmadan mesaji teslim ederdi.
    /// </summary>
    public async Task<Guid> EnqueueRawAsync(string eventType, string payloadJson, string sourceModule)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
        var signal = scope.ServiceProvider.GetRequiredService<IOutboxSignal>();

        var message = new OutboxMessage
        {
            Id = Guid.NewGuid(),
            EventType = eventType,
            Payload = payloadJson,
            SourceModule = sourceModule,
            OccurredAtUtc = DateTimeOffset.UtcNow,
            Status = OutboxMessageStatus.Pending,
            NextAttemptAtUtc = DateTimeOffset.UtcNow
        };

        dbContext.Messages.Add(message);
        await dbContext.SaveChangesAsync();
        signal.Signal();

        return message.Id;
    }

    /// <summary>Islenmis bir mesaji yeniden teslime acar — "ayni mesaj iki kez geldi" senaryosu.</summary>
    public async Task RedeliverAsync(Guid messageId)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();
        var signal = scope.ServiceProvider.GetRequiredService<IOutboxSignal>();

        await dbContext.Messages
            .Where(message => message.Id == messageId)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(message => message.Status, OutboxMessageStatus.Pending)
                .SetProperty(message => message.ProcessedAtUtc, (DateTimeOffset?)null));

        signal.Signal();
    }

    public Task WaitUntilProcessedAsync(Guid messageId) =>
        Eventually.TrueAsync(
            async () => await FindAsync(messageId) is { Status: OutboxMessageStatus.Processed },
            $"outbox mesajı {messageId} işlenmedi");

    /// <summary>Kuyrukta bekleyen (henuz teslim edilmemis) mesaj kalmadigini bekler.</summary>
    public Task WaitUntilDrainedAsync() =>
        Eventually.TrueAsync(
            async () =>
            {
                await using var scope = factory.Services.CreateAsyncScope();
                var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();

                return !await dbContext.Messages
                    .AnyAsync(message => message.Status == OutboxMessageStatus.Pending);
            },
            "outbox kuyruğu boşalmadı");
}
