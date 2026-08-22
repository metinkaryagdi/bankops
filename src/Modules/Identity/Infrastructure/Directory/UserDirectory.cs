using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Identity;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Identity.Infrastructure.Directory;

/// <summary>
/// <see cref="IUserDirectory"/> sozlesmesinin Identity tarafindaki implementasyonu.
/// Diger moduller SADECE bu sozlesmeyi gorur; <c>User</c> aggregate'i disari sizmaz.
/// </summary>
internal sealed class UserDirectory(IdentityDbContext dbContext) : IUserDirectory
{
    public async Task<UserInfo?> FindByIdAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await dbContext.Users
            .AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => new UserInfo(u.Id, u.UserName, u.FullName, u.Role, u.BranchId, u.IsActive))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<UserInfo>> FindByRoleAsync(
        string role,
        Guid? branchId = null,
        CancellationToken cancellationToken = default)
    {
        var query = dbContext.Users.AsNoTracking().Where(u => u.Role == role && u.IsActive);
        if (branchId is not null) query = query.Where(u => u.BranchId == branchId);

        return await query
            .Select(u => new UserInfo(u.Id, u.UserName, u.FullName, u.Role, u.BranchId, u.IsActive))
            .ToListAsync(cancellationToken);
    }

    public async Task<BranchInfo?> FindBranchAsync(Guid branchId, CancellationToken cancellationToken = default) =>
        await dbContext.Branches
            .AsNoTracking()
            .Where(b => b.Id == branchId)
            .Select(b => new BranchInfo(b.Id, b.Code, b.Name, b.City, b.IsActive))
            .FirstOrDefaultAsync(cancellationToken);

    public async Task<IReadOnlyList<BranchInfo>> ListBranchesAsync(CancellationToken cancellationToken = default) =>
        await dbContext.Branches
            .AsNoTracking()
            .OrderBy(b => b.Code)
            .Select(b => new BranchInfo(b.Id, b.Code, b.Name, b.City, b.IsActive))
            .ToListAsync(cancellationToken);
}
