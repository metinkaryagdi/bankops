using BankOps.Modules.Loan.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Loan.Application.Applications;

/// <summary>
/// Onay motorunun kararini kredi basvurusuna yansitir. Ledger'daki karsiligiyla ayni desen:
/// <c>RequestType</c> filtresi + opak payload'in geri okunmasi.
/// </summary>
internal sealed class LoanApprovalDecisionHandler(
    LoanDbContext dbContext,
    IClock clock,
    IEventBus eventBus,
    ILogger<LoanApprovalDecisionHandler> logger)
    : INotificationHandler<ApprovalGrantedIntegrationEvent>,
      INotificationHandler<ApprovalRejectedIntegrationEvent>
{
    public Task Handle(ApprovalGrantedIntegrationEvent notification, CancellationToken cancellationToken) =>
        ApplyDecisionAsync(
            notification.RequestType, notification.PayloadJson, notification.CheckerUserId,
            notification.Comment, approved: true, cancellationToken);

    public Task Handle(ApprovalRejectedIntegrationEvent notification, CancellationToken cancellationToken) =>
        ApplyDecisionAsync(
            notification.RequestType, notification.PayloadJson, notification.CheckerUserId,
            notification.Comment, approved: false, cancellationToken);

    private async Task ApplyDecisionAsync(
        string requestType,
        string payloadJson,
        Guid checkerUserId,
        string? comment,
        bool approved,
        CancellationToken cancellationToken)
    {
        if (requestType != ApprovalRequestTypes.LoanApplication) return;

        var payload = BankOpsJson.Deserialize<LoanApprovalPayload>(payloadJson);
        if (payload is null)
        {
            logger.LogError("Kredi onay payload'i cozulemedi.");
            return;
        }

        var application = await dbContext.Applications
            .FirstOrDefaultAsync(a => a.Id == payload.ApplicationId, cancellationToken);

        if (application is null)
        {
            logger.LogError("Onay karari geldi ama basvuru bulunamadi: {ApplicationId}", payload.ApplicationId);
            return;
        }

        if (application.Status != LoanApplicationStatus.PendingApproval)
        {
            logger.LogInformation(
                "Basvuru {ApplicationNumber} zaten '{Status}' durumunda; onay karari atlandi.",
                application.ApplicationNumber, application.Status);
            return;
        }

        var result = approved
            ? application.Approve(checkerUserId, comment ?? "Onaylandi.", clock.UtcNow)
            : application.Reject(checkerUserId, comment ?? "Onay reddedildi.", clock.UtcNow);

        if (result.IsFailure)
        {
            logger.LogError("Kredi karari uygulanamadi: {Error}", result.Error);
            return;
        }

        await eventBus.PublishAsync(new LoanApplicationDecidedIntegrationEvent(
            application.Id, application.ApplicationNumber, application.Status,
            checkerUserId, application.DecisionReason), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Kredi basvurusu {ApplicationNumber} -> {Status}", application.ApplicationNumber, application.Status);
    }
}
