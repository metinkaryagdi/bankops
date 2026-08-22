using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Compliance.Application.Cases;

public sealed record ComplianceCaseListItem(
    Guid CaseId,
    string CaseNumber,
    Guid AccountId,
    string AccountNumber,
    Guid? TransactionId,
    string RuleCode,
    string RuleName,
    RiskSeverity Severity,
    string Description,
    decimal? Amount,
    string Currency,
    ComplianceCaseStatus Status,
    Guid? AssignedToUserId,
    Guid? ReleaseApprovalRequestId,
    string? ReviewNotes,
    Guid BranchId,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? UpdatedAtUtc);

public sealed record ListComplianceCasesQuery(
    ComplianceCaseStatus? Status = null,
    RiskSeverity? MinSeverity = null,
    int Take = 100) : IRequest<Result<IReadOnlyList<ComplianceCaseListItem>>>;

internal sealed class ListComplianceCasesQueryHandler(ComplianceDbContext dbContext)
    : IRequestHandler<ListComplianceCasesQuery, Result<IReadOnlyList<ComplianceCaseListItem>>>
{
    public async Task<Result<IReadOnlyList<ComplianceCaseListItem>>> Handle(
        ListComplianceCasesQuery request,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Cases.AsNoTracking().AsQueryable();

        if (request.Status is not null) query = query.Where(c => c.Status == request.Status);
        if (request.MinSeverity is not null) query = query.Where(c => c.Severity >= request.MinSeverity);

        var items = await query
            .OrderByDescending(c => c.Severity)
            .ThenByDescending(c => c.CreatedAtUtc)
            .Take(Math.Clamp(request.Take, 1, 300))
            .Select(c => new ComplianceCaseListItem(
                c.Id, c.CaseNumber, c.AccountId, c.AccountNumber, c.TransactionId, c.RuleCode, c.RuleName,
                c.Severity, c.Description, c.Amount, c.Currency, c.Status, c.AssignedToUserId,
                c.ReleaseApprovalRequestId, c.ReviewNotes, c.BranchId, c.CreatedAtUtc, c.UpdatedAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<ComplianceCaseListItem>>(items);
    }
}

public sealed record AccountObservationItem(
    Guid TransactionId,
    string Direction,
    string MovementType,
    decimal Amount,
    string Currency,
    decimal BalanceAfter,
    DateTimeOffset OccurredAtUtc);

/// <summary>Uyum uzmaninin bir hesabin son hareketlerini incelemesi icin.</summary>
public sealed record GetAccountObservationsQuery(Guid AccountId, int Take = 50)
    : IRequest<Result<IReadOnlyList<AccountObservationItem>>>;

internal sealed class GetAccountObservationsQueryHandler(ComplianceDbContext dbContext)
    : IRequestHandler<GetAccountObservationsQuery, Result<IReadOnlyList<AccountObservationItem>>>
{
    public async Task<Result<IReadOnlyList<AccountObservationItem>>> Handle(
        GetAccountObservationsQuery request,
        CancellationToken cancellationToken)
    {
        var items = await dbContext.Observations
            .AsNoTracking()
            .Where(o => o.AccountId == request.AccountId)
            .OrderByDescending(o => o.OccurredAtUtc)
            .Take(Math.Clamp(request.Take, 1, 200))
            .Select(o => new AccountObservationItem(
                o.TransactionId, o.Direction.ToString(), o.MovementType.ToString(),
                o.Amount, o.Currency, o.BalanceAfter, o.OccurredAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<AccountObservationItem>>(items);
    }
}
