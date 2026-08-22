using BankOps.Shared.Contracts.Audit;
using BankOps.Shared.Infrastructure.Outbox;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.BatchOps.Application;

/// <summary>Teslim edilemeyip dead letter'a dusmus tek bir outbox satiri.</summary>
public sealed record OutboxDeadLetterItem(
    Guid MessageId,
    long Sequence,
    string EventType,
    string SourceModule,
    string? CorrelationId,
    DateTimeOffset OccurredAtUtc,
    int AttemptCount,
    string? LastError,
    string Payload);

/// <summary>
/// Dead letter listesi + kuyrugun anlik sagligi.
/// <para>
/// <see cref="PendingCount"/> bilincli olarak burada: "5 dead letter var" tek basina
/// yanilticidir — kuyrukta 20.000 bekleyen mesaj varsa problem dead letter degil,
/// duran dispatcher'dir.
/// </para>
/// </summary>
public sealed record OutboxDeadLetterPage(
    int TotalCount,
    int PendingCount,
    IReadOnlyList<OutboxDeadLetterItem> Items);

public sealed record ListOutboxDeadLettersQuery(int Take = 50) : IRequest<Result<OutboxDeadLetterPage>>;

/// <summary>
/// KARAR NOTU — outbox yonetimi neden BatchOps modulunde?
/// <para>
/// Outbox bir modul degil ALTYAPIDIR (paylasilan <c>outbox</c> schema'si, modul basina tablo yok).
/// Kendisine ait bir domaini olmadigi icin dokuzuncu bir modul acmak, icinde tek bir tablo
/// sorgusu olan bos bir sinir uretirdi. BatchOps ise zaten operasyonel yuzeydir: gun sonu ve
/// saklama politikalari da isin kendisini YAPMAZ, sirasini yonetir ve sonucunu raporlar —
/// dead letter yonetimi ayni ailedendir.
/// </para>
/// <para>
/// Mimari sinir delinmiyor: BatchOps baska bir MODULUN persistence'ina degil, paylasilan
/// altyapinin <see cref="OutboxDbContext"/>'ine bakiyor (mimari test modul basina tek
/// DbContext kuralini modulun KENDI assembly'sinde tanimli tipler icin uygular).
/// </para>
/// </summary>
internal sealed class ListOutboxDeadLettersQueryHandler(OutboxDbContext dbContext)
    : IRequestHandler<ListOutboxDeadLettersQuery, Result<OutboxDeadLetterPage>>
{
    public async Task<Result<OutboxDeadLetterPage>> Handle(
        ListOutboxDeadLettersQuery request,
        CancellationToken cancellationToken)
    {
        var totalCount = await dbContext.Messages
            .CountAsync(message => message.Status == OutboxMessageStatus.Abandoned, cancellationToken);

        var pendingCount = await dbContext.Messages
            .CountAsync(message => message.Status == OutboxMessageStatus.Pending, cancellationToken);

        // En yeni arizalar once: operator son bozulani arar, ilk bozulani degil.
        var items = await dbContext.Messages
            .AsNoTracking()
            .Where(message => message.Status == OutboxMessageStatus.Abandoned)
            .OrderByDescending(message => message.Sequence)
            .Take(Math.Clamp(request.Take, 1, 200))
            .Select(message => new OutboxDeadLetterItem(
                message.Id,
                message.Sequence,
                message.EventType,
                message.SourceModule,
                message.CorrelationId,
                message.OccurredAtUtc,
                message.AttemptCount,
                message.LastError,
                message.Payload))
            .ToListAsync(cancellationToken);

        return Result.Success(new OutboxDeadLetterPage(totalCount, pendingCount, items));
    }
}

public sealed record RequeueOutboxMessageResult(
    Guid MessageId,
    string EventType,
    string SourceModule,
    int PreviousAttemptCount,
    string? PreviousError,
    DateTimeOffset RequeuedAtUtc);

public sealed record RequeueOutboxMessageCommand(Guid MessageId)
    : IRequest<Result<RequeueOutboxMessageResult>>;

/// <summary>
/// Dead letter'a dusmus bir mesaji yeniden teslime acar.
/// <para>
/// <b>Neden guvenli:</b> teslim garantisi zaten "en az bir kez"dir ve tuketiciler bu yuzden
/// idempotent olmak ZORUNDADIR (Ledger <c>:approved</c> anahtari, Compliance benzersizlik
/// kontrolu, Loan durum makinesi). Yeniden teslim, dispatcher'in normalde kendiliginden
/// yaptigi seyin elle tetiklenmis halidir; yeni bir risk sinifi acmaz.
/// </para>
/// <para>
/// <b>KARAR NOTU — deneme sayaci sifirlanir.</b> Aksi halde satir <c>Pending</c> olur olmaz
/// dispatcher onu alir, <c>AttemptCount >= MaxAttempts</c> gorur ve ilk hatada aninda tekrar
/// dead letter yapar — yani "yeniden teslime ac" dugmesi tek bir deneme hakki bile vermezdi.
/// </para>
/// <para>
/// <b>KARAR NOTU — <c>LastError</c> silinmez.</b> Operator mesaji tekrar kuyruga koyduktan
/// sonra da "neden dusmustu" bilgisine ihtiyac duyar. Alan, teslim BASARILI olunca dispatcher
/// tarafindan temizlenir; yeni bir hata olursa uzerine yazilir.
/// </para>
/// </summary>
internal sealed class RequeueOutboxMessageCommandHandler(
    OutboxDbContext dbContext,
    IOutboxSignal signal,
    IAuditRecorder auditRecorder,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<RequeueOutboxMessageCommandHandler> logger)
    : IRequestHandler<RequeueOutboxMessageCommand, Result<RequeueOutboxMessageResult>>
{
    private static readonly Error NotDeadLettered = Error.Conflict(
        "batch.outbox.not_dead_lettered",
        "Yalnizca teslim edilemeyen (dead letter) mesajlar yeniden teslime acilabilir.");

    public async Task<Result<RequeueOutboxMessageResult>> Handle(
        RequeueOutboxMessageCommand request,
        CancellationToken cancellationToken)
    {
        var message = await dbContext.Messages
            .AsNoTracking()
            .FirstOrDefaultAsync(row => row.Id == request.MessageId, cancellationToken);

        if (message is null)
        {
            return Result.Failure<RequeueOutboxMessageResult>(Error.NotFound(
                "batch.outbox.message_not_found",
                $"Outbox mesaji bulunamadi: {request.MessageId}."));
        }

        if (message.Status != OutboxMessageStatus.Abandoned)
        {
            return Result.Failure<RequeueOutboxMessageResult>(NotDeadLettered);
        }

        var now = clock.UtcNow;

        // Durum kosulu guncellemenin ICINDE: iki operator ayni satira ayni anda basarsa
        // yalnizca biri kazanir, digeri 409 alir. Ikinci teslim tuketiciler idempotent
        // oldugu icin zararsiz olurdu ama audit'te "iki kisi yeniden acti" gorunmesi
        // yaniltici olurdu — gerceklesen tek bir aksiyondur.
        var affected = await dbContext.Messages
            .Where(row => row.Id == request.MessageId && row.Status == OutboxMessageStatus.Abandoned)
            .ExecuteUpdateAsync(setter => setter
                .SetProperty(row => row.Status, OutboxMessageStatus.Pending)
                .SetProperty(row => row.AttemptCount, 0)
                .SetProperty(row => row.NextAttemptAtUtc, now)
                .SetProperty(row => row.ProcessedAtUtc, (DateTimeOffset?)null),
                cancellationToken);

        if (affected == 0)
        {
            return Result.Failure<RequeueOutboxMessageResult>(NotDeadLettered);
        }

        await RecordAsync(message, now, cancellationToken);

        // Dispatcher'i uyandir: yoklama araligini beklemeye gerek yok.
        signal.Signal();

        logger.LogWarning(
            "Outbox dead letter yeniden teslime acildi. Mesaj={MessageId}, Tip={EventType}, " +
            "Kaynak={SourceModule}, Deneme={AttemptCount}, Operator={UserName}",
            message.Id, message.EventType, message.SourceModule, message.AttemptCount, currentUser.UserName);

        return Result.Success(new RequeueOutboxMessageResult(
            message.Id,
            message.EventType,
            message.SourceModule,
            message.AttemptCount,
            message.LastError,
            now));
    }

    /// <summary>
    /// "Kim yeniden teslime acti" sorusunun cevabi denetim izine DUSMELIDIR: bu, sistemin
    /// modul sinirlarini asan bir yan etkiyi elle tetikleyen tek uctur.
    /// <para>
    /// Ayri bir kayit yaziliyor cunku generic <c>AuditActionFilter</c> yalnizca HTTP yolunu ve
    /// route argumanini gorur; mesajin TIPI, kaynak modulu ve <b>olayi doguran korelasyon
    /// kimligi</b> onun elinde yoktur. Zinciri ("gise transferi -> onay -> defter kaydi")
    /// izlemek icin gereken deger tam olarak budur.
    /// </para>
    /// </summary>
    private async Task RecordAsync(
        OutboxMessage message,
        DateTimeOffset occurredAtUtc,
        CancellationToken cancellationToken)
    {
        try
        {
            await auditRecorder.RecordAsync(new AuditEntry
            {
                Module = BankOpsModules.BatchOps,
                Category = AuditCategory.UserAction,
                EventType = "Outbox.DeadLetterRequeued",
                OccurredAtUtc = occurredAtUtc,
                UserId = currentUser.UserId,
                UserName = currentUser.UserName,
                Role = currentUser.Role,
                BranchId = currentUser.BranchId,
                EntityType = "OutboxMessage",
                EntityId = message.Id.ToString(),
                DataJson = BankOpsJson.Serialize(new
                {
                    eventType = message.EventType,
                    sourceModule = message.SourceModule,
                    attemptCount = message.AttemptCount,
                    lastError = message.LastError,
                    // Olayi DOGURAN istegin kimligi; audit satirinin kendi korelasyonu degil.
                    originCorrelationId = message.CorrelationId
                }),
                CorrelationId = currentUser.CorrelationId,
                IpAddress = currentUser.IpAddress,
                Summary = $"Dead letter yeniden teslime acildi: {message.EventType} " +
                          $"({message.SourceModule}), {message.AttemptCount} basarisiz deneme sonrasi."
            }, cancellationToken);
        }
        catch (Exception ex)
        {
            // Audit altyapisindaki bir sorun operasyonel kurtarmayi KILITLEMEMELIDIR;
            // ayrica generic aksiyon filtresi istegi zaten ayrica kaydeder.
            logger.LogError(ex, "Dead letter requeue audit kaydi yazilamadi. Mesaj={MessageId}", message.Id);
        }
    }
}
