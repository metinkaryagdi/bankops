using MediatR;

namespace BankOps.Shared.Kernel.Events;

/// <summary>
/// Moduller arasi olay. SADECE BankOps.Shared.Contracts icinde tanimlanabilir —
/// bu kural mimari testle dogrulanir (IntegrationEventsMustLiveInContracts).
/// In-process MediatR ile dagitilir; ileride bir message broker'a tasinabilir.
/// </summary>
public interface IIntegrationEvent : INotification
{
    Guid EventId { get; }

    DateTimeOffset OccurredAtUtc { get; }

    /// <summary>Olayi ureten modul adi (audit ve trace icin).</summary>
    string SourceModule { get; }
}

public abstract record IntegrationEvent(string SourceModule) : IIntegrationEvent
{
    public Guid EventId { get; init; } = Guid.NewGuid();

    public DateTimeOffset OccurredAtUtc { get; init; } = DateTimeOffset.UtcNow;
}
