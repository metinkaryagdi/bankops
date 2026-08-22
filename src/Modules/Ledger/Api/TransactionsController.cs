using Asp.Versioning;
using BankOps.Modules.Ledger.Application.Transactions;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BankOps.Modules.Ledger.Api;

/// <summary>
/// Para hareketleri. TUM uclar idempotenttir: istemci bir <c>requestId</c> uretir,
/// ayni <c>requestId</c> ile gelen tekrar istekler yeni kayit olusturmaz
/// (yanit <c>wasIdempotentReplay: true</c> ile doner).
/// <para>
/// Hiz siniri KULLANICI basinadir (giris ucununki IP basina): buradaki tehdit kaba kuvvet
/// degil, hatali bir istemci dongusu ya da kotu niyetli bir operatordur. IP basina olsaydi
/// ayni ag cikisini paylasan bir sube ofisi birbirini kilitlerdi.
/// </para>
/// </summary>
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/ledger/transactions")]
[Authorize(Policy = BankOpsPolicies.TellerOperations)]
[EnableRateLimiting(BankOpsRateLimits.MoneyMovement)]
public sealed class TransactionsController(ISender sender) : BankOpsControllerBase
{
    [HttpPost("deposit")]
    [ProducesResponseType(typeof(MovementResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Deposit(
        [FromBody] DepositCommand command,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command, cancellationToken));

    [HttpPost("withdraw")]
    [ProducesResponseType(typeof(MovementResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Withdraw(
        [FromBody] WithdrawCommand command,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command, cancellationToken));

    /// <summary>
    /// Havale. Konfigure edilmis esigin ustundeyse islem ANINDA GERCEKLESMEZ:
    /// fon bloke edilir ve maker-checker kuyruguna dusen bir onay talebi olusur
    /// (<c>outcome: PendingApproval</c>).
    /// </summary>
    [HttpPost("transfer")]
    [ProducesResponseType(typeof(TransferResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Transfer(
        [FromBody] TransferCommand command,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command, cancellationToken));

    /// <summary>
    /// Doviz cevrimi: yabanci para birimindeki bir hesaptan TRY hesabina cevrim.
    /// Defterde IKI AYRI (her biri kendi icinde dengeli) yevmiye kaydi olusturur.
    /// </summary>
    [HttpPost("convert")]
    [ProducesResponseType(typeof(ConvertCurrencyResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Convert(
        [FromBody] ConvertCurrencyCommand command,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command, cancellationToken));

    /// <summary>
    /// TERS KAYIT. Yanlis girilmis bir islemi duzeltir — kayit SILINMEZ, etkisini notrleyen
    /// yeni bir kayit atilir. Tutar ne olursa olsun HER ZAMAN onaya duser.
    /// </summary>
    [HttpPost("{transactionId:guid}/reverse")]
    [ProducesResponseType(typeof(ReverseTransactionResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    [ProducesResponseType(StatusCodes.Status422UnprocessableEntity)]
    public async Task<IActionResult> Reverse(
        Guid transactionId,
        [FromBody] ReverseRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(
            new ReverseTransactionCommand(request.RequestId, transactionId, request.Reason), cancellationToken));

    public sealed record ReverseRequest(string RequestId, string Reason);
}
