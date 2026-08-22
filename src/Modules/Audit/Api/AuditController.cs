using Asp.Versioning;
using BankOps.Modules.Audit.Application;
using BankOps.Shared.Infrastructure.Web;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.Audit.Api;

/// <summary>
/// Denetim izi. Kayitlar salt-okunurdur; bu controller'da POST/PUT/DELETE UCU YOKTUR
/// ve olmayacaktir — audit log yalnizca sistemin kendisi tarafindan yazilir.
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/audit")]
[Authorize]
public sealed class AuditController(ISender sender) : BankOpsControllerBase
{
    /// <summary>
    /// Denetim izi. Sayfalama <b>keyset</b>'tir: bir sonraki sayfa icin yanittaki
    /// <c>nextCursor</c> degeri <c>?cursor=</c> olarak geri gonderilir. Offset kullanilmaz —
    /// audit satirlari okuma sirasinda yazilmaya devam eder ve <c>OFFSET</c> pencereyi
    /// kaydirarak satirlarin tekrarlanmasina/atlanmasina yol acardi.
    /// </summary>
    [HttpGet("log")]
    [ProducesResponseType(typeof(CursorPage<AuditLogItem>), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> Query(
        [FromQuery] string? module,
        [FromQuery] string? eventType,
        [FromQuery] Guid? userId,
        [FromQuery] string? entityId,
        [FromQuery] string? correlationId,
        [FromQuery] DateTimeOffset? fromUtc,
        [FromQuery] DateTimeOffset? toUtc,
        [FromQuery] int take = 100,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new QueryAuditLogQuery(
            module, eventType, userId, entityId, correlationId, fromUtc, toUtc, take, cursor), cancellationToken));
}
