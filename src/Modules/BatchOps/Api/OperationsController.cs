using Asp.Versioning;
using BankOps.Modules.BatchOps.Application;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.BatchOps.Api;

[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/operations")]
[Authorize(Policy = BankOpsPolicies.BackOfficeOperations)]
public sealed class OperationsController(ISender sender) : BankOpsControllerBase
{
    /// <summary>
    /// Gun sonunu ELLE calistirir (demo kolayligi). Zamanlanmis Quartz job'i ile
    /// ayni orkestratoru kullanir. Adim adim sonuc doner.
    /// </summary>
    [HttpPost("end-of-day/run")]
    [ProducesResponseType(typeof(EndOfDayResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RunEndOfDay(
        [FromBody] RunEndOfDayRequest? request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new RunEndOfDayCommand(request?.BusinessDate), cancellationToken));

    [HttpGet("end-of-day/runs")]
    [ProducesResponseType(typeof(IReadOnlyList<EndOfDayRunListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRuns(
        [FromQuery] int take = 30,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new ListEndOfDayRunsQuery(take), cancellationToken));

    /// <summary>
    /// Saklama politikalarini ELLE calistirir. Zamanlanmis job ile ayni orkestratoru kullanir.
    /// Hangi tablodan kac satirin silindigini politika bazinda doner.
    /// </summary>
    [HttpPost("retention/run")]
    [ProducesResponseType(typeof(RetentionRunResult), StatusCodes.Status200OK)]
    public async Task<IActionResult> RunRetention(CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new RunRetentionCommand(), cancellationToken));

    /// <summary>
    /// Teslim edilemeyen (dead letter) outbox mesajlari.
    /// <para>
    /// KARAR NOTU — yetki neden <b>BackOffice</b> (policy Admin'i de kapsar)? Bu bir
    /// kullanici/rol/esik yonetimi degil, OPERASYONEL KURTARMA aksiyonudur; gun sonu ve
    /// saklama politikalariyla ayni ailededir ve ayni ekranin kullanicisina aittir.
    /// Yalnizca Admin'e vermek, arizayi ilk goren operasyon ekibini her seferinde
    /// Admin'i beklemeye zorlardi — dead letter zaten "olay teslim edilemedi" demektir
    /// ve bekleyen her dakika modul tutarsizligini uzatir.
    /// </para>
    /// </summary>
    [HttpGet("outbox/dead-letters")]
    [ProducesResponseType(typeof(OutboxDeadLetterPage), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListDeadLetters(
        [FromQuery] int take = 50,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new ListOutboxDeadLettersQuery(take), cancellationToken));

    /// <summary>
    /// Dead letter'i yeniden teslime acar. Tuketiciler idempotent oldugu icin guvenlidir;
    /// "kim actı" ayrica denetim izine yazilir.
    /// </summary>
    [HttpPost("outbox/dead-letters/{messageId:guid}/requeue")]
    [ProducesResponseType(typeof(RequeueOutboxMessageResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RequeueDeadLetter(
        Guid messageId,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new RequeueOutboxMessageCommand(messageId), cancellationToken));

    [HttpGet("reports/daily")]
    [ProducesResponseType(typeof(IReadOnlyList<DailySummaryReportItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListReports(
        [FromQuery] int take = 30,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new ListDailyReportsQuery(take), cancellationToken));

    public sealed record RunEndOfDayRequest(DateOnly? BusinessDate);
}
