using BankOps.Modules.Approval.Domain;
using BankOps.Modules.Approval.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Approval.Application.Requests;

/// <summary>
/// Bir modulun kuyrukladigi onay talebini gercek bir <see cref="ApprovalRequest"/>'e cevirir.
/// <para>
/// Motorun domain-agnostikligi korunur: burada okunmayan tek sey <c>PayloadJson</c>'dir —
/// olayin tasidigi her sey (tip, ozet, esik sonucu, gerekli rol) motorun kendi diliyle ifade
/// edilmistir. Ledger'i, Loan'u ya da Compliance'i tanimayiz.
/// </para>
/// <para>
/// Teslim "en az bir kez" oldugu icin IDEMPOTENT olmak zorundadir: kimlik cagiran tarafta
/// deterministik uretildiginden ayni olayin ikinci teslimi ikinci bir talep yaratmaz.
/// </para>
/// </summary>
internal sealed class ApprovalRequestedHandler(
    ApprovalDbContext dbContext,
    IClock clock,
    IEventBus eventBus,
    ILogger<ApprovalRequestedHandler> logger)
    : INotificationHandler<ApprovalRequestedIntegrationEvent>
{
    public async Task Handle(ApprovalRequestedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        var alreadyExists = await dbContext.Requests
            .AsNoTracking()
            .AnyAsync(request => request.Id == notification.ApprovalRequestId, cancellationToken);

        if (alreadyExists)
        {
            logger.LogInformation(
                "Onay talebi {ApprovalRequestId} zaten mevcut; tekrar teslim atlandi.",
                notification.ApprovalRequestId);
            return;
        }

        var request = ApprovalRequest.Create(
            notification.ApprovalRequestId,
            notification.RequestType,
            notification.ReferenceId,
            notification.Summary,
            notification.PayloadJson,
            notification.MakerUserId,
            notification.MakerRole,
            notification.BranchId,
            notification.Amount,
            notification.Currency,
            notification.RequiredRole,
            notification.MatchedRuleCode,
            notification.IdempotencyKey,
            clock.UtcNow);

        dbContext.Requests.Add(request);

        await eventBus.PublishAsync(new ApprovalRequestCreatedIntegrationEvent(
            request.Id, request.RequestType, request.ReferenceId, request.Summary, request.MakerUserId,
            request.RequiredRole, request.BranchId, request.Amount, request.Currency), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Onay talebi olusturuldu. Id={ApprovalRequestId}, Tip={RequestType}, Rol={RequiredRole}",
            request.Id, request.RequestType, request.RequiredRole);
    }
}
