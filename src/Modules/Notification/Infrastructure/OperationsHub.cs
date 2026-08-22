using System.Security.Claims;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Notification.Infrastructure;

/// <summary>
/// Operasyon bildirim hub'i.
/// <para>
/// Baglanti kurulurken kullanici ROL ve SUBE gruplarina otomatik eklenir; boylece
/// "Kadikoy subesindeki mudurlere" gibi hedefli yayin yapilabilir. Istemci kendi
/// grubunu SECEMEZ — grup uyeligi token'daki claim'lerden turetilir.
/// </para>
/// </summary>
[Authorize]
public sealed class OperationsHub(ILogger<OperationsHub> logger) : Hub
{
    /// <summary>Istemcinin dinledigi metot adi. Frontend ile paylasilan sozlesme.</summary>
    public const string ClientMethod = "notification";

    public const string HubPath = "/hubs/operations";

    public static string RoleGroup(string role) => $"role:{role}";

    public static string BranchRoleGroup(string role, Guid branchId) => $"role:{role}:branch:{branchId}";

    public static string UserGroup(Guid userId) => $"user:{userId}";

    public override async Task OnConnectedAsync()
    {
        var role = Context.User?.FindFirstValue(ClaimTypes.Role);
        var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier)
                     ?? Context.User?.FindFirstValue("sub");
        var branchIdRaw = Context.User?.FindFirstValue(BankOpsClaims.BranchId);

        if (!string.IsNullOrEmpty(role))
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, RoleGroup(role));

            if (Guid.TryParse(branchIdRaw, out var branchId))
                await Groups.AddToGroupAsync(Context.ConnectionId, BranchRoleGroup(role, branchId));
        }

        if (Guid.TryParse(userId, out var parsedUserId))
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(parsedUserId));

        logger.LogDebug("SignalR baglantisi kuruldu. Rol={Role}, Sube={BranchId}", role, branchIdRaw);
        await base.OnConnectedAsync();
    }
}
