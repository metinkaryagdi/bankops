using BankOps.Modules.Approval.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Approval.Application.Queries;

public sealed record ApprovalListItem(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string Summary,
    decimal? Amount,
    string Currency,
    Guid MakerUserId,
    string MakerRole,
    string RequiredRole,
    string? MatchedRuleCode,
    Guid? BranchId,
    ApprovalStatus Status,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset? DecidedAtUtc,
    Guid? CheckerUserId,
    string? DecisionComment,
    // Talebi ACAN kullanici icin false doner; UI onay butonunu gizler, sebebini gosterir.
    bool CanCurrentUserDecide,
    string? BlockedReason,
    // Talebi acan kullanici onu geri cekebilir (karar DEGILDIR).
    bool CanCurrentUserWithdraw = false);

/// <summary>
/// Checker'in kuyrugu. Gorevler ayriligi geregi kullanicinin KENDI actigi talepler de
/// listelenir ama <c>canCurrentUserDecide=false</c> ile isaretlenir — seffaflik icin gizlenmez.
/// </summary>
public sealed record ListPendingApprovalsQuery(string? RequestType = null, Guid? BranchId = null)
    : IRequest<Result<IReadOnlyList<ApprovalListItem>>>;

internal sealed class ListPendingApprovalsQueryHandler(ApprovalDbContext dbContext, ICurrentUser currentUser)
    : IRequestHandler<ListPendingApprovalsQuery, Result<IReadOnlyList<ApprovalListItem>>>
{
    public async Task<Result<IReadOnlyList<ApprovalListItem>>> Handle(
        ListPendingApprovalsQuery request,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Requests.AsNoTracking().Where(r => r.Status == ApprovalStatus.Pending);

        if (!string.IsNullOrWhiteSpace(request.RequestType))
            query = query.Where(r => r.RequestType == request.RequestType);

        // Admin tum subeleri gorur; digerleri yalnizca kendi subelerini.
        var isAdmin = currentUser.IsInRole(BankOpsRoles.Admin);
        if (!isAdmin)
        {
            var branchId = request.BranchId ?? currentUser.BranchId;
            var userId = currentUser.UserId;

            query = query.Where(r => r.BranchId == null || r.BranchId == branchId);

            // Karar verecegi talepler + KENDI actiklari. Kendi talebini gormek seffafliktir:
            // kullanici islemin nerede takildigini gorur ve gerekirse geri cekebilir.
            query = query.Where(r => r.RequiredRole == currentUser.Role || r.MakerUserId == userId);
        }
        else if (request.BranchId is not null)
        {
            query = query.Where(r => r.BranchId == request.BranchId);
        }

        var requests = await query.OrderBy(r => r.CreatedAtUtc).ToListAsync(cancellationToken);

        var items = requests.Select(r =>
        {
            var isMaker = r.MakerUserId == currentUser.UserId;
            var roleMatches = r.RequiredRole == currentUser.Role || isAdmin;
            var branchMatches = r.BranchId is null || isAdmin || r.BranchId == currentUser.BranchId;

            var blockedReason = isMaker
                ? "Görevler ayrılığı: kendi başlattığınız işlemi onaylayamazsınız."
                : !roleMatches
                    ? $"Bu talep '{r.RequiredRole}' rolü tarafından karara bağlanmalıdır."
                    : !branchMatches
                        ? "Bu talep başka bir şubeye ait."
                        : null;

            return new ApprovalListItem(
                r.Id, r.RequestType, r.ReferenceId, r.Summary, r.Amount, r.Currency,
                r.MakerUserId, r.MakerRole, r.RequiredRole, r.MatchedRuleCode, r.BranchId,
                r.Status, r.CreatedAtUtc, r.DecidedAtUtc, r.CheckerUserId, r.DecisionComment,
                blockedReason is null, blockedReason, CanCurrentUserWithdraw: isMaker);
        }).ToList();

        return Result.Success<IReadOnlyList<ApprovalListItem>>(items);
    }
}

public sealed record ListApprovalHistoryQuery(int Take = 50, Guid? BranchId = null)
    : IRequest<Result<IReadOnlyList<ApprovalListItem>>>;

internal sealed class ListApprovalHistoryQueryHandler(ApprovalDbContext dbContext, ICurrentUser currentUser)
    : IRequestHandler<ListApprovalHistoryQuery, Result<IReadOnlyList<ApprovalListItem>>>
{
    public async Task<Result<IReadOnlyList<ApprovalListItem>>> Handle(
        ListApprovalHistoryQuery request,
        CancellationToken cancellationToken)
    {
        var query = dbContext.Requests.AsNoTracking().Where(r => r.Status != ApprovalStatus.Pending);

        if (!currentUser.IsInRole(BankOpsRoles.Admin, BankOpsRoles.ComplianceOfficer, BankOpsRoles.BackOffice))
        {
            var branchId = request.BranchId ?? currentUser.BranchId;
            query = query.Where(r => r.BranchId == branchId);
        }

        var items = await query
            .OrderByDescending(r => r.DecidedAtUtc)
            .Take(Math.Clamp(request.Take, 1, 200))
            .Select(r => new ApprovalListItem(
                r.Id, r.RequestType, r.ReferenceId, r.Summary, r.Amount, r.Currency,
                r.MakerUserId, r.MakerRole, r.RequiredRole, r.MatchedRuleCode, r.BranchId,
                r.Status, r.CreatedAtUtc, r.DecidedAtUtc, r.CheckerUserId, r.DecisionComment,
                // Gecmis kayitlar uzerinde karar verilemez / geri cekilemez: talep zaten kapandi.
                // Son argüman VARSAYILANI OLSA DA acikca yaziliyor — bir ifade agaci (expression
                // tree) icinde atlanan opsiyonel argüman C# 13'te derlenmez (CS0854). Kod SDK 9
                // ile de derlenebilmelidir: CI ve uretim imaji o surumu kullaniyor.
                false, null, false))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<ApprovalListItem>>(items);
    }
}

public sealed record ApprovalRuleListItem(
    Guid RuleId,
    string Code,
    string RequestType,
    decimal MinAmount,
    string Currency,
    string RequiredRole,
    int Priority,
    string Description,
    bool IsActive);

public sealed record ListApprovalRulesQuery : IRequest<Result<IReadOnlyList<ApprovalRuleListItem>>>;

internal sealed class ListApprovalRulesQueryHandler(ApprovalDbContext dbContext)
    : IRequestHandler<ListApprovalRulesQuery, Result<IReadOnlyList<ApprovalRuleListItem>>>
{
    public async Task<Result<IReadOnlyList<ApprovalRuleListItem>>> Handle(
        ListApprovalRulesQuery request,
        CancellationToken cancellationToken)
    {
        var items = await dbContext.Rules
            .AsNoTracking()
            .OrderBy(r => r.RequestType).ThenByDescending(r => r.Priority)
            .Select(r => new ApprovalRuleListItem(
                r.Id, r.Code, r.RequestType, r.MinAmount, r.Currency,
                r.RequiredRole, r.Priority, r.Description, r.IsActive))
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<ApprovalRuleListItem>>(items);
    }
}

public sealed record UpdateApprovalRuleCommand(
    Guid RuleId,
    decimal MinAmount,
    string RequiredRole,
    int Priority,
    string Description,
    bool IsActive) : IRequest<Result>;

internal sealed class UpdateApprovalRuleCommandHandler(ApprovalDbContext dbContext)
    : IRequestHandler<UpdateApprovalRuleCommand, Result>
{
    public async Task<Result> Handle(UpdateApprovalRuleCommand request, CancellationToken cancellationToken)
    {
        var rule = await dbContext.Rules.FirstOrDefaultAsync(r => r.Id == request.RuleId, cancellationToken);
        if (rule is null)
            return Result.Failure(Error.NotFound("approval.rule.not_found", "Kural bulunamadı."));

        var result = rule.Update(
            request.MinAmount, request.RequiredRole, request.Priority, request.Description, request.IsActive);

        if (result.IsFailure) return result;

        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
