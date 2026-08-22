using Asp.Versioning;
using BankOps.Modules.Identity.Application.Branches;
using BankOps.Modules.Identity.Application.Users;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace BankOps.Modules.Identity.Api;

[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/identity")]
[Authorize]
public sealed class UsersController(ISender sender) : BankOpsControllerBase
{
    [HttpGet("users")]
    [Authorize(Policy = BankOpsPolicies.AdminOnly)]
    [ProducesResponseType(typeof(IReadOnlyList<UserListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListUsers(
        [FromQuery] string? role,
        [FromQuery] Guid? branchId,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ListUsersQuery(role, branchId), cancellationToken));

    [HttpPost("users")]
    [Authorize(Policy = BankOpsPolicies.AdminOnly)]
    [ProducesResponseType(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateUser(
        [FromBody] CreateUserCommand command,
        CancellationToken cancellationToken) =>
        FromResult(
            await sender.Send(command, cancellationToken),
            id => CreatedAtAction(nameof(ListUsers), new { version = "1.0" }, new { userId = id }));

    [HttpPut("users/{userId:guid}/role")]
    [Authorize(Policy = BankOpsPolicies.AdminOnly)]
    public async Task<IActionResult> ChangeRole(
        Guid userId,
        [FromBody] ChangeUserRoleRequest request,
        CancellationToken cancellationToken) =>
        FromResult(await sender.Send(
            new ChangeUserRoleCommand(userId, request.NewRole, request.NewBranchId), cancellationToken));

    [HttpPost("users/{userId:guid}/deactivate")]
    [Authorize(Policy = BankOpsPolicies.AdminOnly)]
    public async Task<IActionResult> Deactivate(Guid userId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new DeactivateUserCommand(userId), cancellationToken));

    /// <summary>
    /// Geçici bir sifre uretir, kullaniciyi ilk giriste zorunlu degisime dusurur ve TUM aktif
    /// oturum biletlerini iptal eder. Donen sifre DUZ METINDIR ve YALNIZCA bu yanitta gorunur —
    /// sunucu onu hicbir yerde saklamaz; admin degeri hesap sahibine kanal disi iletmelidir.
    /// </summary>
    [HttpPost("users/{userId:guid}/reset-password")]
    [Authorize(Policy = BankOpsPolicies.AdminOnly)]
    [ProducesResponseType(typeof(ResetUserPasswordResult), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ResetPassword(Guid userId, CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ResetUserPasswordCommand(userId), cancellationToken));

    /// <summary>Sube listesi — dashboard filtreleri ve kullanici olusturma formu icin.</summary>
    [HttpGet("branches")]
    [ProducesResponseType(typeof(IReadOnlyList<BranchListItem>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ListBranches(CancellationToken cancellationToken) =>
        FromResult(await sender.Send(new ListBranchesQuery(), cancellationToken));

    public sealed record ChangeUserRoleRequest(string NewRole, Guid? NewBranchId);
}
