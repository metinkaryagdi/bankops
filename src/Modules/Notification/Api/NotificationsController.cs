using Asp.Versioning;
using BankOps.Modules.Notification.Application.Inbox;
using BankOps.Shared.Infrastructure.Web;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.Notification.Api;

/// <summary>
/// Bildirim gelen kutusu. Kapsam daima oturum sahibidir — rol veya sube parametresi YOKTUR.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/notifications")]
[Authorize]
public sealed class NotificationsController(ISender sender) : BankOpsControllerBase
{
    /// <summary>
    /// Kullanicinin bildirimleri. <c>unreadOnly=true</c> yalnizca okunmamislari doner.
    /// Daha eskisini yuklemek icin yanittaki <c>nextCursor</c> degeri <c>?cursor=</c> ile
    /// geri gonderilir (keyset sayfalama).
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(NotificationInboxResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> List(
        [FromQuery] bool unreadOnly = false,
        [FromQuery] int take = 50,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new ListNotificationsQuery(unreadOnly, take, cursor), cancellationToken));

    [HttpPost("{notificationId:guid}/read")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> MarkRead(Guid notificationId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new MarkNotificationReadCommand(notificationId), cancellationToken));

    [HttpPost("read-all")]
    [ProducesResponseType(typeof(int), StatusCodes.Status200OK)]
    public async Task<IActionResult> MarkAllRead(CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new MarkAllNotificationsReadCommand(), cancellationToken));
}
