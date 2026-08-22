namespace BankOps.IntegrationTests.Infrastructure;

/// <summary>
/// Moduller arasi tepkiler outbox uzerinden ASENKRON teslim edilir. Sabit <c>Task.Delay</c>
/// hem yavas hem kirilgan olurdu; testler bunun yerine KOSULU yoklar.
/// </summary>
public static class Eventually
{
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(100);

    public static async Task<T> ValueAsync<T>(
        Func<Task<T?>> probe,
        string description,
        TimeSpan? timeout = null)
        where T : class
    {
        var result = await TryAsync(probe, timeout);

        return result ?? throw new TimeoutException(
            $"Beklenen duruma ulasilamadi ({timeout ?? DefaultTimeout}): {description}");
    }

    public static async Task TrueAsync(
        Func<Task<bool>> probe,
        string description,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);

        while (DateTime.UtcNow < deadline)
        {
            if (await probe()) return;
            await Task.Delay(PollInterval);
        }

        throw new TimeoutException(
            $"Beklenen duruma ulasilamadi ({timeout ?? DefaultTimeout}): {description}");
    }

    private static async Task<T?> TryAsync<T>(Func<Task<T?>> probe, TimeSpan? timeout)
        where T : class
    {
        var deadline = DateTime.UtcNow + (timeout ?? DefaultTimeout);

        while (DateTime.UtcNow < deadline)
        {
            var value = await probe();
            if (value is not null) return value;
            await Task.Delay(PollInterval);
        }

        return null;
    }
}
