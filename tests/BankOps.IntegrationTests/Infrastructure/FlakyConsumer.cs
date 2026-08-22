using BankOps.Shared.Contracts.Ledger;
using MediatR;

namespace BankOps.IntegrationTests.Infrastructure;

/// <summary>
/// Kasitli olarak patlayan bir tuketici. Dispatcher'in yeniden deneme ve ustel geri cekilme
/// davranisini gercek veritabani uzerinde dogrulamak icin var.
/// <para>
/// Yalnizca <see cref="Marker"/> ile baslayan bir <c>Reason</c> gordugunde devreye girer;
/// diger tum event'lerde hicbir sey yapmaz, bu yuzden paylasilan uygulamayi bozmaz.
/// </para>
/// </summary>
public sealed class FlakyConsumer : INotificationHandler<AccountUnfrozenIntegrationEvent>
{
    public const string Marker = "outbox-retry-probe";

    private static int _attempts;
    private static int _remainingFailures;

    public static int Attempts => Volatile.Read(ref _attempts);

    public static void Arm(int failureCount)
    {
        Volatile.Write(ref _attempts, 0);
        Volatile.Write(ref _remainingFailures, failureCount);
    }

    public Task Handle(AccountUnfrozenIntegrationEvent notification, CancellationToken cancellationToken)
    {
        if (!notification.Reason.StartsWith(Marker, StringComparison.Ordinal)) return Task.CompletedTask;

        Interlocked.Increment(ref _attempts);

        if (Interlocked.Decrement(ref _remainingFailures) >= 0)
            throw new InvalidOperationException("Kasitli tuketici hatasi (outbox yeniden deneme testi).");

        return Task.CompletedTask;
    }
}
