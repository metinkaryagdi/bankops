using BankOps.Modules.Identity.Infrastructure.Persistence;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Identity.Application.Users;

public sealed record UserListItem(
    Guid UserId,
    string UserName,
    string FullName,
    string Email,
    string Role,
    Guid? BranchId,
    string? BranchCode,
    bool IsActive,
    DateTimeOffset? LastLoginAtUtc);

public sealed record ListUsersQuery(string? Role = null, Guid? BranchId = null)
    : IRequest<Result<IReadOnlyList<UserListItem>>>;

internal sealed class ListUsersQueryHandler(IdentityDbContext dbContext)
    : IRequestHandler<ListUsersQuery, Result<IReadOnlyList<UserListItem>>>
{
    public async Task<Result<IReadOnlyList<UserListItem>>> Handle(
        ListUsersQuery request,
        CancellationToken cancellationToken)
    {
        var query = from user in dbContext.Users.AsNoTracking()
                    join branch in dbContext.Branches.AsNoTracking()
                        on user.BranchId equals branch.Id into branchGroup
                    from branch in branchGroup.DefaultIfEmpty()
                    select new { user, branch };

        if (!string.IsNullOrWhiteSpace(request.Role))
            query = query.Where(x => x.user.Role == request.Role);

        if (request.BranchId is not null)
            query = query.Where(x => x.user.BranchId == request.BranchId);

        var items = await query
            .OrderBy(x => x.user.Role).ThenBy(x => x.user.UserName)
            .Select(x => new UserListItem(
                x.user.Id,
                x.user.UserName,
                x.user.FullName,
                x.user.Email,
                x.user.Role,
                x.user.BranchId,
                x.branch != null ? x.branch.Code : null,
                x.user.IsActive,
                x.user.LastLoginAtUtc))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<UserListItem>>(items);
    }
}

public sealed record CurrentUserProfile(
    Guid UserId,
    string UserName,
    string FullName,
    string Role,
    Guid? BranchId,
    string? BranchCode,
    string? BranchName,
    IReadOnlyList<string> Capabilities,
    /// <summary>
    /// Sayfa yenilendiginde de zorunlu degisimin sürdügünü bilmek icin: yalnizca giris
    /// yanitina koymak yeterli olmazdi, cunku oturum <c>/auth/me</c> ile geri yuklenir.
    /// </summary>
    bool MustChangePassword);

public sealed record GetCurrentUserQuery : IRequest<Result<CurrentUserProfile>>;

internal sealed class GetCurrentUserQueryHandler(IdentityDbContext dbContext, ICurrentUser currentUser)
    : IRequestHandler<GetCurrentUserQuery, Result<CurrentUserProfile>>
{
    public async Task<Result<CurrentUserProfile>> Handle(
        GetCurrentUserQuery request,
        CancellationToken cancellationToken)
    {
        var user = await dbContext.Users
            .AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == currentUser.UserId, cancellationToken);

        if (user is null)
            return Result.Failure<CurrentUserProfile>(Error.NotFound("identity.user.not_found", "Kullanici bulunamadi."));

        var branch = user.BranchId is null
            ? null
            : await dbContext.Branches.AsNoTracking().FirstOrDefaultAsync(b => b.Id == user.BranchId, cancellationToken);

        return Result.Success(new CurrentUserProfile(
            user.Id,
            user.UserName,
            user.FullName,
            user.Role,
            user.BranchId,
            branch?.Code,
            branch?.Name,
            RoleCapabilities.For(user.Role),
            user.MustChangePassword));
    }
}

/// <summary>
/// Frontend'in menu/rota gorunurlugunu suruklemesi icin rol -> yetenek haritasi.
/// Gercek yetkilendirme SUNUCUDA policy'lerle yapilir; bu sadece UI ipucudur.
/// </summary>
public static class RoleCapabilities
{
    public static IReadOnlyList<string> For(string role) => role switch
    {
        BankOpsRoles.Teller => ["ledger.operate", "ledger.read", "audit.read.own"],
        BankOpsRoles.LoanOfficer => ["loan.operate", "loan.read", "ledger.read", "audit.read.own"],
        BankOpsRoles.BranchManager =>
            ["approval.decide", "ledger.read", "loan.read", "branch.summary", "audit.read.branch"],
        BankOpsRoles.ComplianceOfficer =>
            ["compliance.review", "ledger.read", "ledger.freeze", "audit.read.all"],
        BankOpsRoles.BackOffice => ["batch.operate", "batch.read", "ledger.read", "audit.read.all"],
        BankOpsRoles.Admin =>
        [
            "identity.manage", "approval.configure", "batch.operate", "compliance.review",
            "ledger.read", "loan.read", "audit.read.all"
        ],
        _ => []
    };
}
