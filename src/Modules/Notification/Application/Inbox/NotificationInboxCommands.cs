using BankOps.Modules.Notification.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Notification.Application.Inbox;

/// <summary>
/// Bildirimi okundu isaretler.
/// <para>
/// Sahiplik kontrolu sorgunun KENDISINDEDIR: kayit hem kimlige hem kullaniciya gore
/// aranir. Baskasinin bildirimi icin "yetkiniz yok" yerine "bulunamadi" donmek bilincli
/// bir tercihtir — aksi halde uc, baska kullanicilarin bildirim kimliklerini dogrulayan
/// bir sizinti kanali olurdu.
/// </para>
/// </summary>
public sealed record MarkNotificationReadCommand(Guid NotificationId) : IRequest<Result>;

internal sealed class MarkNotificationReadCommandHandler(
    NotificationDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<MarkNotificationReadCommand, Result>
{
    public async Task<Result> Handle(MarkNotificationReadCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;

        var item = await dbContext.Inbox.FirstOrDefaultAsync(
            i => i.Id == request.NotificationId && i.UserId == userId, cancellationToken);

        if (item is null)
        {
            return Result.Failure(Error.NotFound(
                "notification.not_found", "Bildirim bulunamadı."));
        }

        // Tekrarlanan istek hata degildir: ilk okuma zamani korunur.
        item.MarkRead(clock.UtcNow);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}

/// <summary>Rozeti tek hamlede temizler.</summary>
public sealed record MarkAllNotificationsReadCommand : IRequest<Result<int>>;

internal sealed class MarkAllNotificationsReadCommandHandler(
    NotificationDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<MarkAllNotificationsReadCommand, Result<int>>
{
    public async Task<Result<int>> Handle(
        MarkAllNotificationsReadCommand request,
        CancellationToken cancellationToken)
    {
        var userId = currentUser.UserId;

        var unread = await dbContext.Inbox
            .Where(i => i.UserId == userId && i.ReadAtUtc == null)
            .ToListAsync(cancellationToken);

        if (unread.Count == 0) return Result.Success(0);

        foreach (var item in unread) item.MarkRead(clock.UtcNow);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(unread.Count);
    }
}
