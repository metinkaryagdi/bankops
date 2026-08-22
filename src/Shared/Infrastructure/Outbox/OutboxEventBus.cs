using BankOps.Shared.Kernel.Events;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// <see cref="IEventBus"/>'in outbox destekli implementasyonu.
/// <para>
/// KARAR NOTU: Arayuz DEGISMEDI — moduller hala "olayi yayinla" der ve outbox'in
/// varligindan haberdar degildir. Degisen tek sey <b>cagri sirasidir</b>: yayinlama
/// artik commit'ten ONCE cagrilir, cunku outbox satiri is verisiyle ayni transaction'a
/// girmek zorundadir. Bu, outbox pattern'in tanimi geregidir; "once kaydet sonra yayinla"
/// sirasi zaten kaybi mumkun kilan siraydi.
/// </para>
/// <para>
/// Teslim artik SENKRON DEGILDIR: tuketiciler, transaction commit oldiktan sonra
/// arka plandaki <see cref="OutboxDispatcher"/> tarafindan cagrilir. Bu, moduller arasi
/// tepkileri "eventual consistent" yapar — bedeli budur, karsiligi ise olayin hic
/// kaybolmamasidir.
/// </para>
/// </summary>
internal sealed class OutboxEventBus(IOutboxWriter writer) : IEventBus
{
    public Task PublishAsync(IIntegrationEvent integrationEvent, CancellationToken cancellationToken = default)
    {
        writer.Enqueue(integrationEvent);
        return Task.CompletedTask;
    }

    public Task PublishAsync(
        IEnumerable<IIntegrationEvent> integrationEvents,
        CancellationToken cancellationToken = default)
    {
        foreach (var integrationEvent in integrationEvents)
        {
            writer.Enqueue(integrationEvent);
        }

        return Task.CompletedTask;
    }
}
