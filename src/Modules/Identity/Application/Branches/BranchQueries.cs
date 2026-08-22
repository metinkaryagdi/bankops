using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Identity.Application.Branches;

public sealed record BranchListItem(Guid BranchId, string Code, string Name, string City, bool IsActive, int UserCount);

public sealed record ListBranchesQuery : IRequest<Result<IReadOnlyList<BranchListItem>>>;

internal sealed class ListBranchesQueryHandler(IdentityDbContext dbContext)
    : IRequestHandler<ListBranchesQuery, Result<IReadOnlyList<BranchListItem>>>
{
    public async Task<Result<IReadOnlyList<BranchListItem>>> Handle(
        ListBranchesQuery request,
        CancellationToken cancellationToken)
    {
        var items = await dbContext.Branches
            .AsNoTracking()
            .OrderBy(b => b.Code)
            .Select(b => new BranchListItem(
                b.Id,
                b.Code,
                b.Name,
                b.City,
                b.IsActive,
                dbContext.Users.Count(u => u.BranchId == b.Id && u.IsActive)))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<BranchListItem>>(items);
    }
}
