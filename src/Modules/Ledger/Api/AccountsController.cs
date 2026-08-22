using Asp.Versioning;
using BankOps.Modules.Ledger.Application.Accounts;
using BankOps.Modules.Ledger.Application.Queries;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.Ledger.Api;

[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/ledger/accounts")]
[Authorize]
public sealed class AccountsController(ISender sender) : BankOpsControllerBase
{
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<AccountListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] Guid? branchId,
        [FromQuery] string? search,
        [FromQuery] bool includeGeneralLedger = false,
        [FromQuery] int take = 100,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(
            new ListAccountsQuery(branchId, search, includeGeneralLedger, take), cancellationToken));

    [HttpGet("{accountId:guid}")]
    [ProducesResponseType(typeof(AccountListItem), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(Guid accountId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new GetAccountQuery(accountId), cancellationToken));

    /// <summary>
    /// Hesap ekstresi. Yuruyen bakiye okuma modelinde saklanmaz, anlik hesaplanir.
    /// Sayfalama <b>keyset</b>'tir: daha eskisi icin yanittaki <c>nextCursor</c> degeri
    /// <c>?cursor=</c> ile geri gonderilir.
    /// </summary>
    [HttpGet("{accountId:guid}/statement")]
    [ProducesResponseType(typeof(AccountStatement), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Statement(
        Guid accountId,
        [FromQuery] int take = 100,
        [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default) =>
        FromResult(await sender.Send(new GetAccountStatementQuery(accountId, take, cursor), cancellationToken));

    /// <summary>
    /// Bakiyeyi event'lerden sifirdan yeniden hesaplar ve projeksiyonla karsilastirir.
    /// Event sourcing'in dogrulanabilirligini gosteren demo ucu.
    /// </summary>
    [HttpGet("{accountId:guid}/replay")]
    [Authorize(Policy = BankOpsPolicies.AuditRead)]
    [ProducesResponseType(typeof(AccountReplayReport), StatusCodes.Status200OK)]
    public async Task<IActionResult> Replay(Guid accountId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ReplayAccountQuery(accountId), cancellationToken));

    [HttpPost]
    [Authorize(Policy = BankOpsPolicies.TellerOperations)]
    [ProducesResponseType(typeof(OpenAccountResponse), StatusCodes.Status201Created)]
    public async Task<IActionResult> Open(
        [FromBody] OpenAccountCommand command,
        CancellationToken cancellationToken) =>
        FromResult(
            await sender.Send(command, cancellationToken),
            response => CreatedAtAction(
                nameof(Get), new { accountId = response.AccountId, version = "1.0" }, response));

    [HttpPost("{accountId:guid}/freeze")]
    [Authorize(Policy = BankOpsPolicies.ComplianceReview)]
    public async Task<IActionResult> Freeze(
        Guid accountId,
        [FromBody] ReasonRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new FreezeAccountCommand(accountId, request.Reason), cancellationToken));

    [HttpPost("{accountId:guid}/unfreeze")]
    [Authorize(Policy = BankOpsPolicies.ComplianceReview)]
    public async Task<IActionResult> Unfreeze(
        Guid accountId,
        [FromBody] ReasonRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new UnfreezeAccountCommand(accountId, request.Reason), cancellationToken));

    /// <summary>
    /// Hesap kapatma. Islem ANINDA GERCEKLESMEZ: tutar esigi olmaksizin her zaman
    /// maker-checker kuyruguna duser (<c>ACCOUNT_CLOSURE_ALWAYS</c>).
    /// </summary>
    [HttpPost("{accountId:guid}/close")]
    [Authorize(Policy = BankOpsPolicies.TellerOperations)]
    [ProducesResponseType(typeof(CloseAccountResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Close(
        Guid accountId,
        [FromBody] CloseRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(
            new CloseAccountCommand(request.RequestId, accountId, request.Reason), cancellationToken));

    /// <summary>
    /// Guncel doviz kuru tablosu. Musteriye uygulanan kur (<c>customerRate</c>, spread dahil)
    /// referans (mid) kurdan AYRICA gosterilir — seffaflik icin.
    /// </summary>
    [HttpGet("/api/v{version:apiVersion}/ledger/fx-rates")]
    [ProducesResponseType(typeof(IReadOnlyList<FxRateListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> FxRates(CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ListFxRatesQuery(), cancellationToken));

    public sealed record ReasonRequest(string Reason);

    public sealed record CloseRequest(string RequestId, string Reason);
}
