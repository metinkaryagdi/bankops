using System.Diagnostics;
using BankOps.Shared.Contracts.Retention;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.BatchOps.Application;

public sealed record RetentionPolicyResult(
    string Name,
    int RetentionDays,
    int RemovedCount,
    string Description,
    bool Succeeded,
    long DurationMs);

public sealed record RetentionRunResult(
    DateTimeOffset RanAtUtc,
    int TotalRemoved,
    IReadOnlyList<RetentionPolicyResult> Policies);

/// <summary>
/// Saklama politikalarini sirayla calistirir.
/// <para>
/// BatchOps hangi tablonun ne kadar saklandigini BILMEZ — modul sinirini delmeden bunu
/// bilmesi zaten mumkun degil. Kayitli <see cref="IRetentionPolicy"/> ne varsa onlari
/// calistirir; yeni bir tablo eklendiginde bu sinifa dokunulmaz.
/// </para>
/// <para>
/// Gun sonu orkestratoruyle ayni ilke: bir politika patlarsa sonrakiler YINE DE calisir.
/// Bir tablonun temizlenememesi digerlerinin buyumesine sebep olmamalidir.
/// </para>
/// </summary>
internal sealed class RetentionOrchestrator(
    IEnumerable<IRetentionPolicy> policies,
    IClock clock,
    ILogger<RetentionOrchestrator> logger)
{
    public async Task<RetentionRunResult> RunAsync(CancellationToken cancellationToken)
    {
        var nowUtc = clock.UtcNow;
        var results = new List<RetentionPolicyResult>();

        foreach (var policy in policies)
        {
            var stopwatch = Stopwatch.StartNew();

            try
            {
                var outcome = await policy.ApplyAsync(nowUtc, cancellationToken);
                stopwatch.Stop();

                results.Add(new RetentionPolicyResult(
                    outcome.Name, policy.RetentionDays, outcome.RemovedCount, outcome.Description,
                    Succeeded: true, stopwatch.ElapsedMilliseconds));

                logger.LogInformation(
                    "Saklama politikasi calisti. Tablo={Table}, Silinen={Removed}, Sonuc={Description}",
                    outcome.Name, outcome.RemovedCount, outcome.Description);
            }
            catch (Exception ex)
            {
                stopwatch.Stop();
                logger.LogError(ex, "Saklama politikasi basarisiz: {Table}", policy.Name);

                results.Add(new RetentionPolicyResult(
                    policy.Name, policy.RetentionDays, 0, $"Beklenmeyen hata: {ex.Message}",
                    Succeeded: false, stopwatch.ElapsedMilliseconds));
            }
        }

        return new RetentionRunResult(nowUtc, results.Sum(r => r.RemovedCount), results);
    }
}

/// <summary>Saklama politikalarini elle calistirir (zamanlanmis job ile ayni yolu kullanir).</summary>
public sealed record RunRetentionCommand : IRequest<Result<RetentionRunResult>>;

internal sealed class RunRetentionCommandHandler(RetentionOrchestrator orchestrator)
    : IRequestHandler<RunRetentionCommand, Result<RetentionRunResult>>
{
    public async Task<Result<RetentionRunResult>> Handle(
        RunRetentionCommand request,
        CancellationToken cancellationToken) =>
        Result.Success(await orchestrator.RunAsync(cancellationToken));
}
