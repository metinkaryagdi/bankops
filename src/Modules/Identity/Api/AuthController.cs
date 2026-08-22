using Asp.Versioning;
using BankOps.Modules.Identity.Application.Authentication;
using BankOps.Modules.Identity.Application.Users;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace BankOps.Modules.Identity.Api;

[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/auth")]
public sealed class AuthController(ISender sender) : BankOpsControllerBase
{
    /// <summary>
    /// Kullanici adi + sifre ile JWT alir.
    /// <para>
    /// Hiz siniri IP basinadir ve hesap kilitlemesinden BAGIMSIZ bir savunmadir: kilitleme
    /// tek bir hesabi korur, farkli kullanici adlariyla yapilan bir dagitim hicbir kilidi
    /// tetiklemeden PBKDF2 maliyetiyle sunucuyu mesgul edebilirdi.
    /// </para>
    /// </summary>
    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting(BankOpsRateLimits.Authentication)]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Login([FromBody] LoginCommand command, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command, cancellationToken));

    /// <summary>
    /// Oturumu uzatir: gecerli bir refresh token karsiliginda YENI bir access token ve
    /// YENI bir refresh token doner (rotasyon).
    /// <para>
    /// <c>[AllowAnonymous]</c>: cagrildigi an access token'in suresi zaten dolmus olur —
    /// gecerli bir token istemek, ucun butun amacini ortadan kaldirirdi. Yetkiyi bilet
    /// kendisi tasir. Hiz siniri giris ucuyla AYNI kovadadir: ikisi de kimlik dogrulama
    /// yuzeyidir ve kaba kuvvete acilan tek kapiyi olustururlar.
    /// </para>
    /// </summary>
    [HttpPost("refresh")]
    [AllowAnonymous]
    [EnableRateLimiting(BankOpsRateLimits.Authentication)]
    [ProducesResponseType(typeof(LoginResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    [ProducesResponseType(StatusCodes.Status429TooManyRequests)]
    public async Task<IActionResult> Refresh(
        [FromBody] RefreshSessionCommand command,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command, cancellationToken));

    /// <summary>
    /// Cikis: sunulan oturum bileti iptal edilir. Bilet gonderilmese de 204 doner —
    /// "cikamadim" diye ekranda kalan bir kullanici, cikmis bir kullanicidan kotudur.
    /// </summary>
    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    public async Task<IActionResult> Logout(
        [FromBody] SignOutCommand? command,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command ?? new SignOutCommand(null), cancellationToken));

    /// <summary>
    /// Kullanicinin KENDI sifresini degistirmesi. Basarili olursa o kullanicinin
    /// <b>tum aktif oturum biletleri</b> dusurulur (kendi biletleri dahil).
    /// </summary>
    [HttpPost("change-password")]
    [Authorize]
    [ProducesResponseType(typeof(ChangePasswordResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> ChangePassword(
        [FromBody] ChangePasswordCommand command,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(command, cancellationToken));

    /// <summary>Oturum acmis kullanicinin profili + UI yetenek listesi.</summary>
    [HttpGet("me")]
    [Authorize]
    [ProducesResponseType(typeof(CurrentUserProfile), StatusCodes.Status200OK)]
    public async Task<IActionResult> Me(CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new GetCurrentUserQuery(), cancellationToken));
}
