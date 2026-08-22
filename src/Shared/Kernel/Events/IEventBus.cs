using MediatR;

namespace BankOps.Shared.Kernel.Events;

/// <summary>
/// Moduller arasi olay yayinlama yuzeyi. Bugun MediatR'in in-process publish'i;
/// yarin bir broker adaptoru. Modul kodu MediatR'i degil bu arayuzu gorur.
/// </summary>
public interface IEventBus
{
    Task PublishAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default);

    Task PublishAsync(IEnumerable<IIntegrationEvent> integrationEvents, CancellationToken cancellationToken = default);
}

public sealed class InProcessEventBus(IPublisher publisher) : IEventBus
{
    public Task PublishAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default) =>
        publisher.Publish(integrationEvent, cancellationToken);

    public async Task PublishAsync(
        IEnumerable<IIntegrationEvent> integrationEvents,
        CancellationToken cancellationToken = default)
    {
        foreach (var integrationEvent in integrationEvents)
        {
            await publisher.Publish(integrationEvent, cancellationToken);
        }
    }
}
