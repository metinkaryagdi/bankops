using System.Collections.Frozen;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// Outbox satirindaki tip adini gercek .NET tipine cevirir.
/// <para>
/// Yalnizca <c>BankOps.Shared.Contracts</c> assembly'si taranir — integration event'lerin
/// baska bir yerde tanimlanamayacagi zaten mimari testle garanti altinda. Bu sayede
/// outbox, hicbir modul assembly'sini tanimadan mesaji cozebilir.
/// </para>
/// </summary>
public sealed class IntegrationEventTypeResolver
{
    private readonly FrozenDictionary<string, Type> _byName;

    public IntegrationEventTypeResolver()
    {
        var contractsAssembly = typeof(Contracts.Ledger.ILedgerService).Assembly;

        _byName = contractsAssembly.GetTypes()
            .Where(type => typeof(IIntegrationEvent).IsAssignableFrom(type)
                           && type is { IsAbstract: false, IsInterface: false }
                           && type.FullName is not null)
            .ToFrozenDictionary(type => type.FullName!, type => type, StringComparer.Ordinal);
    }

    public static string NameOf(IIntegrationEvent integrationEvent) =>
        integrationEvent.GetType().FullName
        ?? throw new InvalidOperationException("Integration event tipinin tam adı çözülemedi.");

    public Type? Resolve(string eventTypeName) =>
        _byName.TryGetValue(eventTypeName, out var type) ? type : null;

    /// <summary>Tanimli tum integration event tipleri (teshis ve test icin).</summary>
    public IReadOnlyCollection<string> KnownEventTypes => _byName.Keys;
}
