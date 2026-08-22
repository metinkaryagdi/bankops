using System.Text.Json;
using BankOps.Shared.Contracts.Notification;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace BankOps.Shared.Infrastructure.Outbox;

/// <summary>
/// Outbox satirlarini sirayla tuketicilere teslim eden arka plan yayincisi.
/// <para>
/// <b>Teslim garantisi:</b> "en az bir kez". Tuketiciler cagrildiktan sonra fakat satir
/// isaretlenmeden once surec duserse mesaj TEKRAR teslim edilir. Bu kacinilmazdir
/// (isaretleme ile tuketicinin transaction'i farkli sinirlarda) ve dogru cozumu
/// tuketicilerin idempotent olmasidir — Ledger <c>:approved</c> anahtarini, Compliance
/// unique index'i, Loan durum kontrolunu bu yuzden kullanir.
/// </para>
/// <para>
/// <b>Sira:</b> mesajlar <c>sequence</c> sirasina gore islenir. Basarisiz bir mesaj sonraki
/// mesajlari BLOKE ETMEZ; geri cekilme suresi kadar bekleyip yeniden denenir. Yani kesin
/// global siralama degil, "en iyi caba + idempotent tuketici" modeli benimsenmistir —
/// tek bir zehirli mesajin tum modul iletisimini durdurmasi bundan daha kotu olurdu.
/// </para>
/// </summary>
public sealed class OutboxDispatcher(
    IServiceScopeFactory scopeFactory,
    IOutboxSignal signal,
    IntegrationEventTypeResolver typeResolver,
    IOptions<OutboxOptions> options,
    IClock clock,
    ILogger<OutboxDispatcher> logger)
    : BackgroundService
{
    private readonly OutboxOptions _options = options.Value;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.EnableDispatcher)
        {
            logger.LogWarning("Outbox dispatcher KAPALI. Integration event'ler teslim edilmeyecek.");
            return;
        }

        logger.LogInformation(
            "Outbox dispatcher basladi. Yoklama={PollInterval}, Demet={BatchSize}, MaksDeneme={MaxAttempts}",
            _options.PollInterval, _options.BatchSize, _options.MaxAttempts);

        while (!stoppingToken.IsCancellationRequested)
        {
            var dispatched = 0;

            try
            {
                dispatched = await ProcessBatchAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // Dongu ASLA olmemeli: outbox durursa moduller arasi iletisim durur.
                logger.LogError(ex, "Outbox turu basarisiz oldu; bir sonraki turda yeniden denenecek.");
            }

            // Bir seyler teslim edildiyse hemen devam et (birikmis kuyrugu bosalt),
            // aksi halde sinyali ya da yoklama suresini bekle.
            if (dispatched == 0)
            {
                await signal.WaitAsync(_options.PollInterval, stoppingToken);
            }
        }

        logger.LogInformation("Outbox dispatcher durdu.");
    }

    private async Task<int> ProcessBatchAsync(CancellationToken cancellationToken)
    {
        List<OutboxMessage> batch;
        var now = clock.UtcNow;

        await using (var scope = scopeFactory.CreateAsyncScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<OutboxDbContext>();

            batch = await dbContext.Messages
                .AsNoTracking()
                .Where(message => message.Status == OutboxMessageStatus.Pending
                                  && message.NextAttemptAtUtc <= now)
                .OrderBy(message => message.Sequence)
                .Take(_options.BatchSize)
                .ToListAsync(cancellationToken);
        }

        var dispatched = 0;

        foreach (var message in batch)
        {
            if (cancellationToken.IsCancellationRequested) break;
            if (await DispatchAsync(message, cancellationToken)) dispatched++;
        }

        return dispatched;
    }

    /// <summary>Tek mesaji teslim eder. Her mesaj KENDI scope'unda islenir (temiz DbContext/Marten oturumu).</summary>
    private async Task<bool> DispatchAsync(OutboxMessage message, CancellationToken cancellationToken)
    {
        await using var scope = scopeFactory.CreateAsyncScope();

        // Olayi DOGURAN istegin korelasyon kimligini teslim scope'una tasi: audit'te
        // "gise transferi -> onay -> defter kaydi" zinciri tek bir iple izlenebilsin.
        scope.ServiceProvider.GetRequiredService<CorrelationContext>().Adopt(message.CorrelationId);

        try
        {
            var eventType = typeResolver.Resolve(message.EventType);
            if (eventType is null)
            {
                // Tipi cozulemeyen mesaj yeniden denemekle duzelmez: dogrudan dead letter.
                var reason = $"Integration event tipi cozulemedi: {message.EventType}";
                await AbandonAsync(scope.ServiceProvider, message, reason, cancellationToken);
                await RaiseDeadLetterAlarmAsync(message, reason, cancellationToken);
                return false;
            }

            if (JsonSerializer.Deserialize(message.Payload, eventType, BankOpsJson.Options)
                is not IIntegrationEvent integrationEvent)
            {
                const string reason = "Payload deserialize edilemedi.";
                await AbandonAsync(scope.ServiceProvider, message, reason, cancellationToken);
                await RaiseDeadLetterAlarmAsync(message, reason, cancellationToken);
                return false;
            }

            var publisher = scope.ServiceProvider.GetRequiredService<IPublisher>();
            await publisher.Publish(integrationEvent, cancellationToken);

            // Tuketiciler yeni olay yayinladiysa ve kendi transaction'larina yazmadiysa kalanlari bosalt.
            await scope.ServiceProvider.GetRequiredService<IOutboxFlusher>().FlushAsync(cancellationToken);

            await MarkProcessedAsync(scope.ServiceProvider, message, cancellationToken);
            return true;
        }
        catch (Exception ex)
        {
            // Tuketici patladiysa onun kuyrukladigi olaylar da yayinlanmamalidir:
            // is transaction'i geri alindi, duyurusu ortada kalmasin.
            scope.ServiceProvider.GetRequiredService<IOutboxWriter>().DiscardPending();

            await ScheduleRetryAsync(scope.ServiceProvider, message, ex, cancellationToken);
            return false;
        }
    }

    private async Task MarkProcessedAsync(
        IServiceProvider serviceProvider,
        OutboxMessage message,
        CancellationToken cancellationToken)
    {
        var dbContext = serviceProvider.GetRequiredService<OutboxDbContext>();
        var now = clock.UtcNow;
        var attemptCount = message.AttemptCount + 1;
        var messageId = message.Id;

        await dbContext.Messages
            .Where(row => row.Id == messageId)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(row => row.Status, OutboxMessageStatus.Processed)
                .SetProperty(row => row.AttemptCount, attemptCount)
                .SetProperty(row => row.ProcessedAtUtc, now)
                .SetProperty(row => row.LastError, (string?)null),
                cancellationToken);
    }

    private async Task ScheduleRetryAsync(
        IServiceProvider serviceProvider,
        OutboxMessage message,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var attemptCount = message.AttemptCount + 1;

        if (attemptCount >= _options.MaxAttempts)
        {
            logger.LogError(exception,
                "Outbox mesaji {MessageId} ({EventType}) {Attempts} denemede teslim edilemedi; dead letter.",
                message.Id, message.EventType, attemptCount);

            var reason = Describe(exception);
            await AbandonAsync(serviceProvider, message, reason, cancellationToken);
            await RaiseDeadLetterAlarmAsync(message, reason, cancellationToken);
            return;
        }

        var delay = _options.BackoffFor(attemptCount);

        logger.LogWarning(exception,
            "Outbox mesaji {MessageId} ({EventType}) teslim edilemedi. Deneme={Attempt}, sonraki deneme {Delay} sonra.",
            message.Id, message.EventType, attemptCount, delay);

        var dbContext = serviceProvider.GetRequiredService<OutboxDbContext>();
        var messageId = message.Id;
        var nextAttemptAtUtc = clock.UtcNow.Add(delay);
        var error = Describe(exception);

        await dbContext.Messages
            .Where(row => row.Id == messageId)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(row => row.AttemptCount, attemptCount)
                .SetProperty(row => row.NextAttemptAtUtc, nextAttemptAtUtc)
                .SetProperty(row => row.LastError, error),
                cancellationToken);
    }

    /// <summary>
    /// Bir mesaj dead letter'a dustugunde BackOffice rolune haber verir.
    /// <para>
    /// <b>KARAR NOTU — neden outbox uzerinden degil?</b> Bu alarmin kendisi
    /// <see cref="OutboxDispatcher"/>'in ICINDEN dogar; teslim edilemeyen bir mesaj icin
    /// outbox'a YENI bir mesaj yazmak dongu riski tasir — aninin ta kendisi outbox'in
    /// calismadigini (ya da zorlandigini) gosteriyor olabilir, alarmin da ayni kaderi
    /// paylasmasi tam da ihtiyac duyulan anda sessiz kalmasi demektir. Bunun yerine
    /// <see cref="INotificationDispatcher"/> DOGRUDAN cagrilir: SignalR yayini + gelen kutusu
    /// yazimi outbox'i hic gormeyen, kendi DbContext'ine senkron yazan ayri bir yoldur
    /// (bkz. <c>SignalRNotificationDispatcher.SendToRoleAsync</c>).
    /// </para>
    /// <para>
    /// <b>KARAR NOTU — neden yuzlerce mesaj yuzlerce bildirim uretmiyor?</b> Alarmin KENDI
    /// korelasyon kimligi, mesajin kimligi degil 5 dakikalik bir zaman penceresidir
    /// (<see cref="BucketId"/>). Gelen kutusunun var olan tekrar-anahtari mekanizmasi
    /// (<c>korelasyon:kind:referans</c>, benzersiz indeksle korunur) bu sayede AYNI ariza
    /// dalgasinda dusen onlarca mesaji tek bir alarm satirina toplar — yeni bir esikleme
    /// mekanizmasi icat etmek yerine var olan altyapi yeniden kullanilir. Taze bir scope
    /// acilir (mesajin kendi scope'u DEGIL): o scope zaten mesajin KENDI korelasyonunu
    /// benimsemis durumda, alarmin penceresi onunla karismamali.
    /// </para>
    /// </summary>
    private async Task RaiseDeadLetterAlarmAsync(OutboxMessage message, string reason, CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopeFactory.CreateAsyncScope();

            scope.ServiceProvider.GetRequiredService<CorrelationContext>().Adopt(BucketId(clock.UtcNow));

            var dispatcher = scope.ServiceProvider.GetRequiredService<INotificationDispatcher>();

            await dispatcher.SendToRoleAsync(
                BankOpsRoles.BackOffice,
                branchId: null,
                new NotificationMessage(
                    NotificationKinds.OutboxDeadLetter,
                    "Teslim edilemeyen olay",
                    $"{message.EventType} ({message.SourceModule}) teslim edilemedi: {reason}",
                    NotificationSeverity.Critical,
                    DeepLink: "/outbox"),
                cancellationToken);
        }
        catch (Exception ex)
        {
            // Alarmin kendisi patlasa bile dispatcher DURMAMALI: mesaj zaten dead letter
            // olarak isaretlendi, bu ikincil (best-effort) bir bildirim adimidir.
            logger.LogError(ex, "Dead letter alarmi gonderilemedi. Mesaj={MessageId}", message.Id);
        }
    }

    /// <summary>5 dakikalik pencere — ayni ariza dalgasinda dusen mesajlar TEK alarma toplanir.</summary>
    private static string BucketId(DateTimeOffset now)
    {
        var bucketStart = new DateTimeOffset(
            now.Year, now.Month, now.Day, now.Hour, now.Minute - (now.Minute % 5), 0, now.Offset);

        return $"outbox-dead-letter:{bucketStart:yyyyMMddHHmm}";
    }

    private static async Task AbandonAsync(
        IServiceProvider serviceProvider,
        OutboxMessage message,
        string reason,
        CancellationToken cancellationToken)
    {
        var dbContext = serviceProvider.GetRequiredService<OutboxDbContext>();
        var messageId = message.Id;
        var attemptCount = message.AttemptCount + 1;

        await dbContext.Messages
            .Where(row => row.Id == messageId)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(row => row.Status, OutboxMessageStatus.Abandoned)
                .SetProperty(row => row.AttemptCount, attemptCount)
                .SetProperty(row => row.LastError, reason),
                cancellationToken);
    }

    private static string Describe(Exception exception)
    {
        var text = $"{exception.GetType().Name}: {exception.Message}";
        return text.Length <= 2000 ? text : text[..2000];
    }
}
