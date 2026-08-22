using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Kernel.Results;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Compliance.Infrastructure;

/// <summary>
/// Compliance'in disariya actigi tek senkron sorgu yuzeyi.
/// Ledger, gerekirse islem oncesi bir hesapta acik suphe kaydi olup olmadigini buradan ogrenir.
/// </summary>
internal sealed class ComplianceGateway(ComplianceDbContext dbContext) : IComplianceGateway
{
    public async Task<Result<AccountRestrictionInfo>> GetAccountRestrictionAsync(
        Guid accountId,
        CancellationToken cancellationToken = default)
    {
        var openCases = await dbContext.Cases
            .AsNoTracking()
            .Where(c => c.AccountId == accountId
                        && (c.Status == ComplianceCaseStatus.Open
                            || c.Status == ComplianceCaseStatus.UnderReview
                            || c.Status == ComplianceCaseStatus.PendingRelease))
            .Select(c => c.Severity)
            .ToListAsync(cancellationToken);

        return Result.Success(new AccountRestrictionInfo(
            accountId,
            openCases.Count > 0,
            openCases.Count > 0 ? openCases.Max() : null,
            openCases.Count));
    }
}
