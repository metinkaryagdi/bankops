using System.Diagnostics;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Shared.Kernel.Behaviors;

/// <summary>
/// Her komut/sorgu icin structured log satiri: kim, ne, ne kadar surdu, sonuc ne oldu.
/// Audit log'un kendisi degildir (o Audit modulunde) — bu operasyonel telemetridir.
/// </summary>
public sealed class LoggingBehavior<TRequest, TResponse>(
    ILogger<LoggingBehavior<TRequest, TResponse>> logger,
    ICurrentUser currentUser)
    : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
    where TResponse : Result
{
    public async Task<TResponse> Handle(
        TRequest request,
        RequestHandlerDelegate<TResponse> next,
        CancellationToken cancellationToken)
    {
        var requestName = typeof(TRequest).Name;
        var stopwatch = Stopwatch.StartNew();

        using var scope = logger.BeginScope(new Dictionary<string, object?>
        {
            ["CorrelationId"] = currentUser.CorrelationId,
            ["UserName"] = currentUser.IsAuthenticated ? currentUser.UserName : "anonymous",
            ["Role"] = currentUser.IsAuthenticated ? currentUser.Role : "-",
            ["BranchId"] = currentUser.BranchId
        });

        var response = await next();
        stopwatch.Stop();

        if (response.IsSuccess)
        {
            logger.LogInformation(
                "{RequestName} basarili ({ElapsedMs} ms)", requestName, stopwatch.ElapsedMilliseconds);
        }
        else
        {
            logger.LogWarning(
                "{RequestName} basarisiz ({ElapsedMs} ms): {ErrorCode} - {ErrorMessage}",
                requestName, stopwatch.ElapsedMilliseconds, response.Error.Code, response.Error.Message);
        }

        return response;
    }
}
