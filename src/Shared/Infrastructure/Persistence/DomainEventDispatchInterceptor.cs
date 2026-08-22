using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Primitives;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace BankOps.Shared.Infrastructure.Persistence;

/// <summary>
/// Aggregate'lerde biriken domain event'leri SaveChanges SONRASI dagitir.
/// <para>
/// KARAR NOTU: Event'ler transaction'dan SONRA dagitiliyor — yani "en fazla bir kez" teslim.
/// Gercek bir sistemde outbox tablosu ile "en az bir kez" garantisi verilirdi; bu projede
/// outbox BILINCLI OLARAK kapsam disi (Flowgent projesinde zaten gosteriliyor).
/// Ledger modulu bu riski TASIMAZ: orada dogruluk kaynagı event store'un kendisidir ve
/// projeksiyonlar inline (ayni transaction) yazilir.
/// </para>
/// </summary>
public sealed class DomainEventDispatchInterceptor(IPublisher publisher) : SaveChangesInterceptor
{
    public override async ValueTask<int> SavedChangesAsync(
        SaveChangesCompletedEventData eventData,
        int result,
        CancellationToken cancellationToken = default)
    {
        var context = eventData.Context;
        if (context is null) return result;

        var aggregates = context.ChangeTracker
            .Entries<IHasDomainEvents>()
            .Where(entry => entry.Entity.DomainEvents.Count > 0)
            .Select(entry => entry.Entity)
            .ToList();

        var domainEvents = aggregates.SelectMany(a => a.DomainEvents).ToList();

        foreach (var aggregate in aggregates)
        {
            aggregate.ClearDomainEvents();
        }

        foreach (var domainEvent in domainEvents)
        {
            await publisher.Publish(domainEvent, cancellationToken);
        }

        return result;
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result) =>
        SavedChangesAsync(eventData, result).AsTask().GetAwaiter().GetResult();
}

/// <summary>Domain event tasiyan EF entity'leri icin isaretleyici (Kernel'deki arayuzun kisayolu).</summary>
public static class DomainEventEntityExtensions
{
    public static IReadOnlyList<IDomainEvent> DrainDomainEvents(this IHasDomainEvents aggregate)
    {
        var events = aggregate.DomainEvents.ToList();
        aggregate.ClearDomainEvents();
        return events;
    }
}
