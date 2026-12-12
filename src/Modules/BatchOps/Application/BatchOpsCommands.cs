using BankOps.Modules.BatchOps.Domain;
using BankOps.Modules.BatchOps.Infrastructure.Persistence;
using BankOps.Shared.Contracts.BatchOps;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.BatchOps.Application;

/// <summary>
/// "Gun Sonunu Calistir" — demo ve operasyonel kurtarma icin elle tetikleme.
/// Zamanlanmis job ile AYNI orkestratoru kullanir; iki farkli kod yolu yoktur.
/// </summary>
public sealed record RunEndOfDayCommand(DateOnly? BusinessDate) : IRequest<Result<EndOfDayResult>>;

internal sealed class RunEndOfDayCommandHandler(
    EndOfDayOrchestrator orchestrator,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<RunEndOfDayCommand, Result<EndOfDayResult>>
{
    public async Task<Result<EndOfDayResult>> Handle(RunEndOfDayCommand request, CancellationToken cancellationToken)
    {
        var businessDate = request.BusinessDate ?? clock.BusinessDate;

        if (businessDate > clock.BusinessDate)
        {
            return Result.Failure<EndOfDayResult>(Error.Validation(
                "batch.eod.future_date", "Gelecek bir iş günü için gün sonu çalıştırılamaz."));
        }

        return await orchestrator.RunAsync(businessDate, currentUser.UserId, isManual: true, cancellationToken);
    }
}

public sealed record EndOfDayRunListItem(
    Guid RunId,
    DateOnly BusinessDate,
    EndOfDayStatus Status,
    bool IsManual,
    Guid TriggeredByUserId,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset? CompletedAtUtc,
    IReadOnlyList<EndOfDayStepResult> Steps);

public sealed record ListEndOfDayRunsQuery(int Take = 30) : IRequest<Result<IReadOnlyList<EndOfDayRunListItem>>>;

internal sealed class ListEndOfDayRunsQueryHandler(BatchOpsDbContext dbContext)
    : IRequestHandler<ListEndOfDayRunsQuery, Result<IReadOnlyList<EndOfDayRunListItem>>>
{
    public async Task<Result<IReadOnlyList<EndOfDayRunListItem>>> Handle(
        ListEndOfDayRunsQuery request,
        CancellationToken cancellationToken)
    {
        var runs = await dbContext.Runs
            .AsNoTracking()
            .Include(r => r.Steps)
            .OrderByDescending(r => r.StartedAtUtc)
            .Take(Math.Clamp(request.Take, 1, 100))
            .ToListAsync(cancellationToken);

        var items = runs.Select(r => new EndOfDayRunListItem(
            r.Id, r.BusinessDate, r.Status, r.IsManual, r.TriggeredByUserId, r.StartedAtUtc, r.CompletedAtUtc,
            r.Steps.OrderBy(s => s.Sequence)
                .Select(s => new EndOfDayStepResult(s.Name, s.Succeeded, s.Outcome, s.DurationMs))
                .ToList())).ToList();

        return Result.Success<IReadOnlyList<EndOfDayRunListItem>>(items);
    }
}

public sealed record DailySummaryReportItem(
    Guid ReportId,
    DateOnly BusinessDate,
    int JournalEntryCount,
    decimal TotalDebits,
    decimal TotalCredits,
    bool IsBalanced,
    int AccountCount,
    int MismatchCount,
    int InterestAccountsProcessed,
    decimal InterestAccrued,
    string Currency,
    bool IsClean,
    DateTimeOffset GeneratedAtUtc);

public sealed record ListDailyReportsQuery(int Take = 30) : IRequest<Result<IReadOnlyList<DailySummaryReportItem>>>;

internal sealed class ListDailyReportsQueryHandler(BatchOpsDbContext dbContext)
    : IRequestHandler<ListDailyReportsQuery, Result<IReadOnlyList<DailySummaryReportItem>>>
{
    public async Task<Result<IReadOnlyList<DailySummaryReportItem>>> Handle(
        ListDailyReportsQuery request,
        CancellationToken cancellationToken)
    {
        var items = await dbContext.Reports
            .AsNoTracking()
            .OrderByDescending(r => r.BusinessDate)
            .Take(Math.Clamp(request.Take, 1, 100))
            .Select(r => new DailySummaryReportItem(
                r.Id, r.BusinessDate, r.JournalEntryCount, r.TotalDebits, r.TotalCredits, r.IsBalanced,
                r.AccountCount, r.MismatchCount, r.InterestAccountsProcessed, r.InterestAccrued,
                r.Currency, r.IsClean, r.GeneratedAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<DailySummaryReportItem>>(items);
    }
}
