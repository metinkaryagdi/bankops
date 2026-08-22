using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// EMNIYET SUBABI. Bir is akisi olayi yayinlar ama arkasindan hicbir EF/Marten kaydi
/// yapmazsa (ornegin salt-okunur bir islemin sonucunu duyurmak), bekleyen mesajlar
/// bu servis tarafindan kendi kisa transaction'inda yazilir.
/// <para>
/// Bu yol ATOMIK DEGILDIR — bu yuzden istisna degil kural olmamalidir. Olayin is
/// verisiyle birlikte yazilmasi gereken her yerde <c>PublishAsync</c> commit'ten ONCE cagrilir.
/// </para>
/// </summary>
public interface IOutboxFlusher
{
    Task<int> FlushAsync(CancellationToken cancellationToken = default);
}

internal sealed class OutboxFlusher(
    IOutboxWriter writer,
    OutboxDbContext dbContext,
    ILogger<OutboxFlusher> logger)
    : IOutboxFlusher
{
    public async Task<int> FlushAsync(CancellationToken cancellationToken = default)
    {
        if (!writer.HasPending) return 0;

        var messages = writer.DrainPending();

        dbContext.Messages.AddRange(messages);
        await dbContext.SaveChangesAsync(cancellationToken);
        writer.NotifyPersisted();

        logger.LogDebug("{Count} outbox mesaji is transaction'i disinda yazildi.", messages.Count);

        return messages.Count;
    }
}

/// <summary>
/// Her MediatR istegi bittikten sonra bekleyen mesajlarin akibetini belirler.
/// Boru hattinin EN DISINDA durur: handler'in actigi tum transaction'lar kapandiktan
/// sonra hala bekleyen bir sey varsa karar verilir.
/// <para>
/// KRITIK: bosaltma yalnizca <b>basarili</b> sonuclarda yapilir. Handler
/// <c>Result.Failure</c> dondurduyse ya da exception firlattiysa is transaction'i
/// yazilmamistir; o isten dogan olaylari yine de yayinlamak "islem olmadi ama olay
/// yayinlandi" gibi bir hayalet uretirdi — ki bu tam da outbox'in engellemeye
/// calistigi tutarsizligin aynasidir.
/// </para>
/// </summary>
public sealed class OutboxFlushBehavior<TRequest, TResponse>(
    IOutboxWriter writer,
    IOutboxFlusher flusher,
    ILogger<OutboxFlushBehavior<TRequest, TResponse>> logger)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        TResponse response;

        try
        {
            response = await next();
        }
        catch
        {
            Discard(request, "istek exception ile sonlandi");
            throw;
        }

        if (response is Result { IsFailure: true })
        {
            Discard(request, "istek Result.Failure dondu");
            return response;
        }

        try
        {
            await flusher.FlushAsync(cancellationToken);
        }
        catch (Exception ex)
        {
            // Bosaltma basarisiz olsa bile is sonucu geri alinmaz: buraya yalnizca kendi
            // transaction'ina giremeyen (yani kritik olmayan) duyurular duser.
            logger.LogError(ex, "Outbox bosaltilamadi: {Request}", typeof(TRequest).Name);
        }

        return response;
    }

    private void Discard(TRequest request, string reason)
    {
        var discarded = writer.DiscardPending();
        if (discarded == 0) return;

        logger.LogInformation(
            "{Count} outbox mesaji yayinlanmadan atildi ({Request}): {Reason}",
            discarded, typeof(TRequest).Name, reason);
    }
}
