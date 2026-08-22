using BankOps.Shared.Kernel.Exceptions;
using JasperFx.Events;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace BankOps.Api.Infrastructure;

/// <summary>
/// Yakalanmamis istisnalari tek bicimli ProblemDetails'e cevirir.
/// <para>
/// Ozellikle DUYARLI olunan uc durum var:
/// eszamanlilik catismasi (409), idempotency ihlali (409) ve
/// domain invariant ihlali (500 — cunku bu bir KOD HATASIDIR, kullanici hatasi degil).
/// </para>
/// </summary>
internal sealed class GlobalExceptionHandler(ILogger<GlobalExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        var (status, code, detail) = Map(exception);

        if (status >= StatusCodes.Status500InternalServerError)
            logger.LogError(exception, "Islenmeyen hata: {Code}", code);
        else
            logger.LogWarning(exception, "Istek reddedildi: {Code}", code);

        var problem = new ProblemDetails
        {
            Status = status,
            Title = code,
            Detail = detail,
            Type = $"https://bankops.local/errors/{code}",
            Instance = httpContext.Request.Path
        };

        problem.Extensions["errorCode"] = code;
        problem.Extensions["correlationId"] = httpContext.TraceIdentifier;

        httpContext.Response.StatusCode = status;
        await httpContext.Response.WriteAsJsonAsync(problem, cancellationToken);

        return true;
    }

    private static (int Status, string Code, string Detail) Map(Exception exception) => exception switch
    {
        DomainRuleViolationException ex => (
            StatusCodes.Status500InternalServerError,
            ex.Code,
            "Bir domain invariant'i ihlal edildi. Bu bir yazilim hatasidir ve kayda alinmistir."),

        // Marten optimistic concurrency: beklenen stream versiyonu tutmadi.
        EventStreamUnexpectedMaxEventIdException => (
            StatusCodes.Status409Conflict,
            "ledger.concurrent_modification",
            "Hesap ayni anda baska bir islem tarafindan degistirildi. Lutfen tekrar deneyin."),

        DbUpdateConcurrencyException => (
            StatusCodes.Status409Conflict,
            "persistence.concurrent_modification",
            "Kayit siz islem yaparken baska bir kullanici tarafindan degistirildi. Sayfayi yenileyin."),

        DbUpdateException { InnerException: PostgresException { SqlState: "23505" } } => (
            StatusCodes.Status409Conflict,
            "persistence.duplicate",
            "Bu kayit zaten mevcut (benzersizlik kisiti). Ayni istek iki kez gonderilmis olabilir."),

        PostgresException { SqlState: "23505" } => (
            StatusCodes.Status409Conflict,
            "persistence.duplicate",
            "Bu kayit zaten mevcut (benzersizlik kisiti)."),

        // Audit trigger'i UPDATE/DELETE denemesini reddettiginde buraya duser.
        PostgresException { SqlState: "P0001" } ex => (
            StatusCodes.Status403Forbidden,
            "audit.immutable",
            ex.MessageText),

        OperationCanceledException => (
            StatusCodesExtensions.Status499ClientClosedRequest,
            "request.cancelled",
            "Istek istemci tarafindan iptal edildi."),

        InvalidOperationException ex when ex.Message.Contains("append-only", StringComparison.OrdinalIgnoreCase) => (
            StatusCodes.Status403Forbidden,
            "audit.immutable",
            ex.Message),

        _ => (
            StatusCodes.Status500InternalServerError,
            "internal_error",
            "Beklenmeyen bir hata olustu. Korelasyon kimligiyle destek ekibine basvurun.")
    };
}

internal static class StatusCodesExtensions
{
    /// <summary>Nginx'in "client closed request" kodu; ASP.NET sabitlerinde yok.</summary>
    public const int Status499ClientClosedRequest = 499;
}
