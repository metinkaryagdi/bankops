using BankOps.Modules.Notification.Domain;
using BankOps.Modules.Notification.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Identity;
using BankOps.Shared.Contracts.Notification;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Notification.Infrastructure;

/// <summary>
/// <see cref="INotificationDispatcher"/>'in SignalR + gelen kutusu implementasyonu.
/// Cagiran moduller SignalR'i gormez; yarin web push veya e-postaya gecmek
/// yalnizca bu sinifi degistirmeyi gerektirir.
/// <para>
/// KARAR NOTU: Yayin ve KALICI KAYIT ayni yerde yapilir. Bunlar iki ayri sorumluluk gibi
/// gorunur ama tek bir soruya hizmet ederler: "bu kullanici haberdar edildi mi?" Baglantisi
/// olmayan kullanici yayini kacirir; satir olmazsa haber tamamen kaybolur. Sira onemlidir:
/// once YAZ, sonra yayinla — ters sirada, yaziya giden yol patlarsa kullanici gordugu
/// bildirimi gelen kutusunda bulamazdi.
/// </para>
/// <para>
/// Hedef kitle cozumlemesi <see cref="IUserDirectory"/> uzerinden yapilir: Notification
/// modulu Identity'nin tablolarini SORGULAYAMAZ, yalnizca sozlesmesini kullanir.
/// </para>
/// </summary>
internal sealed class SignalRNotificationDispatcher(
    IHubContext<OperationsHub> hubContext,
    NotificationDbContext dbContext,
    IUserDirectory userDirectory,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<SignalRNotificationDispatcher> logger) : INotificationDispatcher
{
    public async Task SendToRoleAsync(
        string role,
        Guid? branchId,
        NotificationMessage message,
        CancellationToken cancellationToken = default)
    {
        var recipients = await userDirectory.FindByRoleAsync(role, branchId, cancellationToken);

        await PersistAsync(
            recipients.Where(r => r.IsActive).Select(r => r.UserId).ToList(),
            message,
            cancellationToken);

        var group = branchId is null
            ? OperationsHub.RoleGroup(role)
            : OperationsHub.BranchRoleGroup(role, branchId.Value);

        await hubContext.Clients.Group(group).SendAsync(OperationsHub.ClientMethod, message, cancellationToken);
    }

    public async Task SendToUserAsync(
        Guid userId,
        NotificationMessage message,
        CancellationToken cancellationToken = default)
    {
        await PersistAsync([userId], message, cancellationToken);

        await hubContext.Clients.Group(OperationsHub.UserGroup(userId))
            .SendAsync(OperationsHub.ClientMethod, message, cancellationToken);
    }

    /// <summary>
    /// Herkese duyuru.
    /// <para>
    /// KARAR NOTU: Bu yol gelen kutusuna YAZMAZ. Duyuru belirli bir kisiye ait bir is
    /// birimi degildir; bankadaki her kullaniciya satir acmak, hicbir zaman okunmayacak
    /// bir fan-out uretirdi. Bugun hicbir handler bu yolu kullanmiyor — kullanan bir
    /// senaryo cikarsa dogru cozum, hedef kitleyi daraltan bir asiri yuk degil, o
    /// senaryonun kendi rolune yayin yapmasidir.
    /// </para>
    /// </summary>
    public Task BroadcastAsync(NotificationMessage message, CancellationToken cancellationToken = default) =>
        hubContext.Clients.All.SendAsync(OperationsHub.ClientMethod, message, cancellationToken);

    private async Task PersistAsync(
        IReadOnlyCollection<Guid> userIds,
        NotificationMessage message,
        CancellationToken cancellationToken)
    {
        if (userIds.Count == 0) return;

        // Teslim "en az bir kez"dir: ayni olay ikinci kez geldiginde ayni anahtar uretilir.
        // Korelasyon kimligi outbox satirinda saklandigi icin yeniden teslimde DEGISMEZ —
        // olayin kendisini ayirt eden, elimizdeki tek kararli deger budur.
        var dedupeKey = BuildDedupeKey(message);

        var alreadyNotified = await dbContext.Inbox
            .Where(i => i.DedupeKey == dedupeKey && userIds.Contains(i.UserId))
            .Select(i => i.UserId)
            .ToListAsync(cancellationToken);

        var newItems = userIds
            .Distinct()
            .Where(userId => !alreadyNotified.Contains(userId))
            .Select(userId => NotificationInboxItem.For(userId, dedupeKey, message, clock.UtcNow))
            .ToList();

        if (newItems.Count == 0)
        {
            logger.LogDebug("Bildirim zaten teslim edilmiş, yeniden yazılmadı. Anahtar={DedupeKey}", dedupeKey);
            return;
        }

        dbContext.Inbox.AddRange(newItems);
        await dbContext.SaveChangesAsync(cancellationToken);
    }

    private string BuildDedupeKey(NotificationMessage message)
    {
        var correlationId = TryReadCorrelationId();
        return $"{correlationId}:{message.Kind}:{message.ReferenceId?.ToString() ?? "-"}";
    }

    /// <summary>
    /// Korelasyon kimligi cozulemezse bildirim ENGELLENMEZ; yalnizca tekrar koruması
    /// zayiflar. Bildirimi kaybetmek, olasi bir cift satirdan daha kotudur.
    /// </summary>
    private string TryReadCorrelationId()
    {
        try
        {
            return currentUser.CorrelationId;
        }
        catch
        {
            return Guid.NewGuid().ToString("N");
        }
    }
}
