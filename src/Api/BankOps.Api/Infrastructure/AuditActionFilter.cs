using BankOps.Shared.Contracts.Audit;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;

namespace BankOps.Api.Infrastructure;

/// <summary>
/// Kullanici AKSIYONLARINI denetim izine yazar.
/// <para>
/// Event tabanli audit "sistemde ne oldu"yu anlatir; bu filtre ise "kim neyi denedi"yi.
/// Ikisi farklidir: basarisiz bir yetki denemesi hicbir domain event uretmez ama
/// denetim acisindan en degerli kayitlardan biridir.
/// </para>
/// <para>
/// GET istekleri kaydedilmez — okuma trafigi audit'i bogar ve degerini dusurur.
/// </para>
/// </summary>
internal sealed class AuditActionFilter(
    IAuditRecorder auditRecorder,
    ICurrentUser currentUser,
    IClock clock,
    ILogger<AuditActionFilter> logger)
    : IAsyncActionFilter
{
    private static readonly string[] SensitiveKeys =
        ["password", "newPassword", "currentPassword", "accessToken", "token", "signingKey"];

    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var method = context.HttpContext.Request.Method;

        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            await next();
            return;
        }

        var executed = await next();

        try
        {
            var statusCode = executed.HttpContext.Response.StatusCode;
            var succeeded = statusCode is >= 200 and < 300;
            var actionName = context.ActionDescriptor.DisplayName ?? "unknown";

            await auditRecorder.RecordAsync(new AuditEntry
            {
                Module = InferModule(context.ActionDescriptor.DisplayName),
                Category = statusCode is StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden
                    ? AuditCategory.SecurityEvent
                    : AuditCategory.UserAction,
                EventType = $"Api.{method}",
                OccurredAtUtc = clock.UtcNow,
                UserId = currentUser.IsAuthenticated ? currentUser.UserId : null,
                UserName = currentUser.IsAuthenticated ? currentUser.UserName : "anonymous",
                Role = currentUser.IsAuthenticated ? currentUser.Role : null,
                BranchId = currentUser.BranchId,
                EntityType = "HttpRequest",
                EntityId = Truncate(context.HttpContext.Request.Path.Value, MaxEntityIdLength),
                DataJson = BankOpsJson.Serialize(Redact(context.ActionArguments)),
                CorrelationId = currentUser.CorrelationId,
                IpAddress = currentUser.IpAddress,
                Summary = $"{method} {context.HttpContext.Request.Path} -> {statusCode} " +
                          $"({(succeeded ? "başarılı" : "reddedildi")}) [{ShortActionName(actionName)}]"
            });
        }
        catch (Exception ex)
        {
            // Audit yazimi istegi BASARISIZ YAPMAZ.
            logger.LogError(ex, "Aksiyon audit kaydı yazılamadı.");
        }
    }

    /// <summary>
    /// Sifre/token gibi alanlar audit'e ASLA ham halde yazilmaz.
    /// Ayrica serilestirilemeyen altyapi tipleri (CancellationToken, Stream, HttpContext...)
    /// disari alinir — bunlar is degeri tasimaz ve JSON serilestiricisini patlatir.
    /// </summary>
    private static Dictionary<string, object?> Redact(IDictionary<string, object?> arguments)
    {
        var redacted = new Dictionary<string, object?>();

        foreach (var (key, value) in arguments)
        {
            if (SensitiveKeys.Contains(key, StringComparer.OrdinalIgnoreCase))
            {
                redacted[key] = "***";
                continue;
            }

            if (value is null)
            {
                redacted[key] = null;
                continue;
            }

            if (IsInfrastructureType(value.GetType())) continue;

            redacted[key] = RedactObject(value);
        }

        return redacted;
    }

    private static bool IsInfrastructureType(Type type) =>
        type == typeof(CancellationToken)
        || typeof(Stream).IsAssignableFrom(type)
        || typeof(HttpContext).IsAssignableFrom(type)
        || typeof(IFormFile).IsAssignableFrom(type)
        || typeof(Delegate).IsAssignableFrom(type)
        || type.FullName?.StartsWith("System.Threading", StringComparison.Ordinal) == true;

    private const int MaxRedactionDepth = 4;

    private static object RedactObject(object value, int depth = 0)
    {
        var type = value.GetType();

        // Basit tipler oldugu gibi gecer.
        if (type.IsPrimitive || type.IsEnum
            || value is string or decimal or DateTime or DateTimeOffset or DateOnly or TimeOnly or TimeSpan or Guid or Uri)
        {
            return value;
        }

        if (depth >= MaxRedactionDepth) return value.ToString() ?? string.Empty;

        if (value is System.Collections.IEnumerable sequence)
        {
            return sequence.Cast<object?>()
                .Take(50)
                .Select(item => item is null ? null : RedactObject(item, depth + 1))
                .ToList();
        }

        var properties = type.GetProperties()
            .Where(p => p.CanRead && p.GetIndexParameters().Length == 0 && !IsInfrastructureType(p.PropertyType))
            .ToList();

        if (properties.Count == 0) return value.ToString() ?? string.Empty;

        var result = new Dictionary<string, object?>();

        foreach (var property in properties)
        {
            result[property.Name] = SensitiveKeys.Contains(property.Name, StringComparer.OrdinalIgnoreCase)
                ? "***"
                : SafeRead(property, value, depth);
        }

        return result;
    }

    private static object? SafeRead(System.Reflection.PropertyInfo property, object value, int depth)
    {
        try
        {
            var read = property.GetValue(value);
            return read is null ? null : RedactObject(read, depth + 1);
        }
        catch
        {
            return "<okunamadı>";
        }
    }

    /// <summary>
    /// <c>BankOps.Modules.Ledger.Api.AccountsController.Get (BankOps.Modules.Ledger)</c> ->
    /// <c>AccountsController.Get</c>. Ozet satiri denetim ekraninda okunur; tam nitelikli ad
    /// orada gurultudur. Modul zaten ayri bir sutunda durur.
    /// </summary>
    /// <summary>
    /// <c>audit.audit_log.entity_id</c> sutununun uzunlugu. Daha uzun bir yol kaydi
    /// veritabaninda reddettirir ve audit hatasi yutuldugu icin iz sessizce kaybolur;
    /// bu yuzden sinir asilirsa yol kirpilir (tam yol Summary'de kalir).
    /// </summary>
    private const int MaxEntityIdLength = 256;

    private static string? Truncate(string? value, int maxLength) =>
        value is { Length: > 0 } && value.Length > maxLength ? value[..maxLength] : value;

    private static string ShortActionName(string displayName)
    {
        var withoutAssembly = displayName.Split(" (", 2)[0];
        var parts = withoutAssembly.Split('.');
        return parts.Length >= 2 ? $"{parts[^2]}.{parts[^1]}" : withoutAssembly;
    }

    /// <summary><c>BankOps.Modules.Ledger.Api.AccountsController.Get</c> -> <c>Ledger</c>.</summary>
    private static string InferModule(string? displayName)
    {
        if (string.IsNullOrEmpty(displayName)) return "Api";

        var parts = displayName.Split('.');
        var index = Array.IndexOf(parts, "Modules");

        return index >= 0 && index + 1 < parts.Length ? parts[index + 1] : "Api";
    }
}
