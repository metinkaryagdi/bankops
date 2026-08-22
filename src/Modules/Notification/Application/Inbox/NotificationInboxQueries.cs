using BankOps.Modules.Notification.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Notification;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Notification.Application.Inbox;

public sealed record NotificationListItem(
    Guid NotificationId,
    string Kind,
    string Title,
    string Body,
    NotificationSeverity Severity,
    string? DeepLink,
    Guid? ReferenceId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? ReadAtUtc)
{
    public bool IsRead => ReadAtUtc is not null;
}

/// <summary>
/// Gelen kutusu yaniti.
/// <para>
/// Rozet icin okunmamis sayisi AYRI hesaplanir: liste kirpilmis olabilir, rozet ise gercek
/// sayiyi gostermelidir. <c>NextCursor</c> null ise kutunun sonuna gelinmistir.
/// </para>
/// <para>
/// KARAR NOTU — burada <c>COUNT</c> neden var? Keyset'in amaci tabloyu bastan sona saymamaktir
/// ve toplam sayi bilincli olarak dondurulmez. <c>UnreadCount</c> istisnadir cunku o bir
/// sayfalama bilgisi degil, <b>urun gereksinimidir</b>: rozet "kutunda kac okunmamis var"
/// sorusunu yanitlar ve indeksli, kullaniciyla sinirli tek bir sorgudur.
/// </para>
/// </summary>
public sealed record NotificationInboxResponse(
    IReadOnlyList<NotificationListItem> Items,
    int UnreadCount,
    string? NextCursor)
{
    public bool HasMore => NextCursor is not null;
}

/// <summary>
/// Kullanicinin kendi gelen kutusu. Kapsam DAIMA oturum sahibidir; baska bir kullanicinin
/// kutusu istenemez — bu yuzden sorguda kullanici kimligi parametre DEGILDIR.
/// <para>
/// Siralama anahtari <c>(CreatedAtUtc, Id)</c>: tek basina zaman YETMEZ, cunku bir outbox
/// teslimi tek bir saat okumasiyla ayni kullaniciya birden fazla satir yazabilir. Esitlik
/// bozucu olmadan bu satirlar sayfa sinirinda sessizce atlanirdi.
/// </para>
/// </summary>
public sealed record ListNotificationsQuery(bool UnreadOnly = false, int Take = 50, string? Cursor = null)
    : IRequest<Result<NotificationInboxResponse>>;

internal sealed class ListNotificationsQueryHandler(
    NotificationDbContext dbContext,
    ICurrentUser currentUser)
    : IRequestHandler<ListNotificationsQuery, Result<NotificationInboxResponse>>
{
    public async Task<Result<NotificationInboxResponse>> Handle(
        ListNotificationsQuery request,
        CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;
        var take = Math.Clamp(request.Take, 1, 200);

        var query = dbContext.Inbox.AsNoTracking().Where(i => i.UserId == userId);

        if (request.UnreadOnly) query = query.Where(i => i.ReadAtUtc == null);

        if (request.Cursor is not null)
        {
            if (!KeysetCursor.TryDecodeTimestampAndId(request.Cursor, out var afterCreatedAt, out var afterId))
                return Result.Failure<NotificationInboxResponse>(KeysetCursor.InvalidCursor);

            query = query.Where(i =>
                i.CreatedAtUtc < afterCreatedAt
                || (i.CreatedAtUtc == afterCreatedAt && i.Id.CompareTo(afterId) < 0));
        }

        // Bir fazla cek: "daha var mi" sorusunu ayri bir sorgu olmadan cevaplar.
        var rows = await query
            .OrderByDescending(i => i.CreatedAtUtc)
            .ThenByDescending(i => i.Id)
            .Take(take + 1)
            .Select(i => new NotificationListItem(
                i.Id, i.Kind, i.Title, i.Body, i.Severity, i.DeepLink, i.ReferenceId, i.CreatedAtUtc, i.ReadAtUtc))
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > take;
        var items = hasMore ? rows[..take] : rows;

        var unreadCount = await dbContext.Inbox
            .CountAsync(i => i.UserId == userId && i.ReadAtUtc == null, cancellationToken);

        return Result.Success(new NotificationInboxResponse(
            items,
            unreadCount,
            hasMore
                ? KeysetCursor.EncodeTimestampAndId(items[^1].CreatedAtUtc, items[^1].NotificationId)
                : null));
    }
}
