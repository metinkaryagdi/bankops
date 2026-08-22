using BankOps.Modules.Audit.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Audit;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Audit.Application;

public sealed record AuditLogItem(
    long Id,
    string Module,
    AuditCategory Category,
    string EventType,
    DateTimeOffset OccurredAtUtc,
    Guid? UserId,
    string? UserName,
    string? Role,
    Guid? BranchId,
    string? EntityType,
    string? EntityId,
    string? Summary,
    string? CorrelationId,
    string? DataJson);

/// <summary>
/// Denetim izi sorgusu. Gorunurluk ROLE GORE KISITLIDIR:
/// sube muduru yalnizca kendi subesini, gise/kredi uzmani yalnizca kendi aksiyonlarini gorur;
/// uyum, operasyon ve admin hepsini gorur.
/// </summary>
/// <summary>
/// Denetim izi sorgusu — keyset (cursor) sayfalamali.
/// <para>
/// Siralama anahtari <c>Id</c>'dir: identity sutunu tekil ve monotondur, yani ek bir
/// esitlik bozucuya ihtiyac duymaz. Ayni saniyede yazilan iki kaydin sirasi da kararlidir —
/// zamana gore sayfalamak burada yeterli OLMAZDI (audit satirlari toplu yazilir).
/// </para>
/// </summary>
public sealed record QueryAuditLogQuery(
    string? Module = null,
    string? EventType = null,
    Guid? UserId = null,
    string? EntityId = null,
    string? CorrelationId = null,
    DateTimeOffset? FromUtc = null,
    DateTimeOffset? ToUtc = null,
    int Take = 100,
    string? Cursor = null) : IRequest<Result<CursorPage<AuditLogItem>>>;

internal sealed class QueryAuditLogQueryHandler(AuditDbContext dbContext, ICurrentUser currentUser)
    : IRequestHandler<QueryAuditLogQuery, Result<CursorPage<AuditLogItem>>>
{
    public async Task<Result<CursorPage<AuditLogItem>>> Handle(
        QueryAuditLogQuery request,
        CancellationToken cancellationToken)
    {
        var query = dbContext.AuditLog.AsNoTracking().AsQueryable();

        query = ApplyVisibilityScope(query);

        if (!string.IsNullOrWhiteSpace(request.Module)) query = query.Where(e => e.Module == request.Module);
        if (!string.IsNullOrWhiteSpace(request.EventType)) query = query.Where(e => e.EventType == request.EventType);
        if (request.UserId is not null) query = query.Where(e => e.UserId == request.UserId);
        if (!string.IsNullOrWhiteSpace(request.EntityId)) query = query.Where(e => e.EntityId == request.EntityId);
        if (!string.IsNullOrWhiteSpace(request.CorrelationId)) query = query.Where(e => e.CorrelationId == request.CorrelationId);
        if (request.FromUtc is not null) query = query.Where(e => e.OccurredAtUtc >= request.FromUtc);
        if (request.ToUtc is not null) query = query.Where(e => e.OccurredAtUtc <= request.ToUtc);

        if (request.Cursor is not null)
        {
            if (!KeysetCursor.TryDecodeLong(request.Cursor, out var afterId))
                return Result.Failure<CursorPage<AuditLogItem>>(KeysetCursor.InvalidCursor);

            // Azalan siralama: imlecten KUCUK kimlikler bir sonraki sayfadir.
            query = query.Where(e => e.Id < afterId);
        }

        var take = Math.Clamp(request.Take, 1, 500);

        // Bir fazla cek: "daha var mi" sorusunu ayri bir COUNT olmadan cevaplar.
        var rows = await query
            .OrderByDescending(e => e.Id)
            .Take(take + 1)
            .Select(e => new AuditLogItem(
                e.Id, e.Module, e.Category, e.EventType, e.OccurredAtUtc, e.UserId, e.UserName,
                e.Role, e.BranchId, e.EntityType, e.EntityId, e.Summary, e.CorrelationId, e.DataJson))
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > take;
        var items = hasMore ? rows[..take] : rows;

        return Result.Success(new CursorPage<AuditLogItem>(
            items,
            hasMore ? KeysetCursor.EncodeLong(items[^1].Id) : null));
    }

    private IQueryable<Domain.AuditLogEntry> ApplyVisibilityScope(IQueryable<Domain.AuditLogEntry> query)
    {
        if (currentUser.IsInRole(BankOpsRoles.Admin, BankOpsRoles.ComplianceOfficer, BankOpsRoles.BackOffice))
            return query;

        if (currentUser.IsInRole(BankOpsRoles.BranchManager))
            return query.Where(e => e.BranchId == currentUser.BranchId);

        // Gise ve kredi uzmani: yalnizca kendi urettigi kayitlar.
        return query.Where(e => e.UserId == currentUser.UserId);
    }
}
