using BankOps.Modules.Approval.Domain;
using BankOps.Modules.Approval.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Approval.Application;

/// <summary>
/// Bir talebin onaya dusup dusmeyecegini ve dusuyorsa hangi rolun karar verecegini belirler.
/// Kurallar veritabanindadir; eslesme onceligine gore en yuksek <c>Priority</c> kazanir.
/// </summary>
internal sealed class ApprovalPolicy(ApprovalDbContext dbContext)
{
    public async Task<ApprovalRule?> ResolveAsync(
        string requestType,
        decimal? amount,
        string currency,
        CancellationToken cancellationToken)
    {
        var candidates = await dbContext.Rules
            .AsNoTracking()
            .Where(r => r.RequestType == requestType && r.IsActive)
            .OrderByDescending(r => r.Priority)
            .ThenByDescending(r => r.MinAmount)
            .ToListAsync(cancellationToken);

        return candidates.FirstOrDefault(rule => rule.Matches(requestType, amount, currency));
    }

    public async Task<ApprovalRequirementInfo> EvaluateAsync(
        string requestType,
        decimal? amount,
        string currency,
        CancellationToken cancellationToken)
    {
        var rule = await ResolveAsync(requestType, amount, currency, cancellationToken);

        return rule is null
            ? new ApprovalRequirementInfo(false, null, null, null)
            : new ApprovalRequirementInfo(true, rule.RequiredRole, rule.Code, rule.MinAmount);
    }
}
