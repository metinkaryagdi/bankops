using MediatR;

namespace BankOps.Shared.Kernel.Events;

/// <summary>
/// Modul ICI olay. Aggregate tarafindan uretilir, ayni process/transaction icinde dagitilir.
/// Modul disina SIZMAZ — disari acilacaksa <see cref="IIntegrationEvent"/> olarak yeniden yayinlanir.
/// </summary>
public interface IDomainEvent : INotification
{
    Guid EventId { get; }

    DateTimeOffset OccurredAtUtc { get; }
}

public abstract record DomainEvent : IDomainEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();

    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
