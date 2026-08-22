using System.Security.Claims;
using BankOps.Shared.Kernel.Abstractions;

namespace BankOps.Api.Infrastructure;

/// <summary>
/// HTTP baglamindan operator kimligini cikarir. Moduller HttpContext'i GORMEZ;
/// yalnizca <see cref="ICurrentUser"/> soyutlamasini bilir.
/// <para>
/// KARAR NOTU: <c>HttpContext</c> YOKSA (Quartz gun sonu job'i, outbox dispatcher, seed)
/// bu tip sessizce <see cref="SystemUser"/> davranisina duser. Once bu yol acik degildi ve
/// sonuc su oluyordu: batch'ten dogan audit satirlarinda kullanici bilgisi bos, kimlik
/// <c>Guid.Empty</c>, <c>IsAuthenticated</c> false. Yani gun sonunun denetim izi
/// "kimin yaptigi belirsiz" satirlardan olusuyordu.
/// </para>
/// <para>
/// Alternatif, Quartz'in job scope'una ayri bir <c>ICurrentUser</c> kaydetmekti (JobFactory /
/// scope decorator). Tek bir dusme yolu, sekiz modulun hicbirini degistirmeden ayni sonucu
/// verdigi ve outbox dispatcher gibi Quartz disi baglamlari da kapsadigi icin tercih edildi.
/// </para>
/// </summary>
internal sealed class HttpCurrentUser(IHttpContextAccessor accessor, CorrelationContext correlation) : ICurrentUser
{
    public const string CorrelationHeader = "X-Correlation-Id";

    /// <summary>Scope basina TEK sistem kimligi — kullanici bilgisi ve rol sabit kalir.</summary>
    private static readonly SystemUser System = new();

    private ClaimsPrincipal? Principal => accessor.HttpContext?.User;

    private bool HasHttpContext => accessor.HttpContext is not null;

    public bool IsAuthenticated =>
        HasHttpContext ? Principal?.Identity?.IsAuthenticated ?? false : System.IsAuthenticated;

    public Guid UserId
    {
        get
        {
            if (!HasHttpContext) return System.UserId;

            return Guid.TryParse(Principal?.FindFirstValue(ClaimTypes.NameIdentifier)
                                 ?? Principal?.FindFirstValue("sub"), out var id)
                ? id
                : Guid.Empty;
        }
    }

    public string UserName =>
        HasHttpContext
            ? Principal?.FindFirstValue(BankOpsClaims.UserName) ?? Principal?.Identity?.Name ?? "anonymous"
            : System.UserName;

    public string Role =>
        HasHttpContext ? Principal?.FindFirstValue(ClaimTypes.Role) ?? string.Empty : System.Role;

    public Guid? BranchId =>
        Guid.TryParse(Principal?.FindFirstValue(BankOpsClaims.BranchId), out var branchId) ? branchId : null;

    public string? IpAddress => accessor.HttpContext?.Connection.RemoteIpAddress?.ToString();

    /// <summary>
    /// Bir istek/job boyunca SABITTIR. Ilk erisimde cozulur ve <see cref="CorrelationContext"/>
    /// icinde saklanir; sonraki erisimler ayni degeri gorur.
    /// </summary>
    public string CorrelationId
    {
        get
        {
            correlation.Adopt(ResolveIncomingCorrelationId());
            return correlation.CorrelationId;
        }
    }

    public bool IsInRole(params string[] roles) =>
        HasHttpContext
            ? roles.Any(role => string.Equals(Role, role, StringComparison.Ordinal))
            : System.IsInRole(roles);

    private string? ResolveIncomingCorrelationId()
    {
        var context = accessor.HttpContext;
        if (context is null) return null;

        if (context.Request.Headers.TryGetValue(CorrelationHeader, out var header)
            && !string.IsNullOrWhiteSpace(header))
        {
            return header.ToString();
        }

        return context.TraceIdentifier;
    }
}
