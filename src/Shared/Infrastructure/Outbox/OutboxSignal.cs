namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// Yazan taraf ile dispatcher arasindaki uyandirma sinyali.
/// <para>
/// Sinyal olmasa da dispatcher <see cref="OutboxOptions.PollInterval"/> ile yoklardi;
/// sinyalin amaci gecikmeyi "yoklama araligi" yerine "milisaniyeler" seviyesine cekmektir.
/// Kacirilan bir sinyal veri kaybina yol ACMAZ, yalnizca teslimi bir yoklama turu geciktirir.
/// </para>
/// </summary>
public interface IOutboxSignal
{
    void Signal();

    Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken);
}

internal sealed class OutboxSignal : IOutboxSignal, IDisposable
{
    private readonly SemaphoreSlim _semaphore = new(0, 1);
    private readonly Lock _gate = new();

    public void Signal()
    {
        // Zaten sinyallenmisse ikinci kez artirma (kapasite 1). Kilit, iki is parcaciginin
        // ayni anda "sinyal yok" gorup SemaphoreFullException uretmesini engeller.
        lock (_gate)
        {
            if (_semaphore.CurrentCount == 0) _semaphore.Release();
        }
    }

    public async Task WaitAsync(TimeSpan timeout, CancellationToken cancellationToken)
    {
        try
        {
            await _semaphore.WaitAsync(timeout, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Kapanis: bekleme sonlandi, cagiran donguyu kendisi keser.
        }
    }

    public void Dispose() => _semaphore.Dispose();
}
