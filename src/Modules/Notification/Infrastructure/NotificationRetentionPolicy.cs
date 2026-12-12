using BankOps.Modules.Notification.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Retention;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace BankOps.Modules.Notification.Infrastructure;

/// <summary>
/// Gelen kutusu saklama politikasi.
/// <para>
/// KARAR NOTU: Yalnizca <b>OKUNMUS</b> bildirimler silinir. Okunmamis bir bildirim, ne kadar
/// eski olursa olsun, kullanicinin henuz gormedigi bir haberdir — izinli olan ya da uzun
/// suredir giris yapmayan biri icin tam da kalicilik istemenin sebebi budur. Yasi degil
/// DURUMU olcut almak, "temizlik" ile "bilgi kaybi" arasindaki farki korur.
/// </para>
/// </summary>
internal sealed class NotificationRetentionPolicy(
    NotificationDbContext dbContext,
    IConfiguration configuration) : IRetentionPolicy
{
    public const string RetentionDaysKey = "BankOps:Notification:ReadRetentionDays";

    public string Name => $"{NotificationDbContext.Schema}.notification_inbox";

    public int RetentionDays => configuration.GetValue(RetentionDaysKey, 90);

    public async Task<RetentionOutcome> ApplyAsync(
        DateTimeOffset nowUtc,
        CancellationToken cancellationToken = default)
    {
        if (RetentionDays <= 0)
            return RetentionOutcome.Skipped(Name, "Saklama süresi 0 veya negatif: temizlik kapalı.");

        var cutoff = nowUtc.AddDays(-RetentionDays);

        var removed = await dbContext.Inbox
            .Where(item => item.ReadAtUtc != null && item.ReadAtUtc < cutoff)
            .ExecuteDeleteAsync(cancellationToken);

        var unread = await dbContext.Inbox.CountAsync(item => item.ReadAtUtc == null, cancellationToken);

        return new RetentionOutcome(
            Name,
            removed,
            $"{removed} okunmuş bildirim silindi ({RetentionDays} günden önce okunanlar). " +
            $"Okunmamış {unread} bildirim yaşından bağımsız olarak KORUNDU.");
    }
}
