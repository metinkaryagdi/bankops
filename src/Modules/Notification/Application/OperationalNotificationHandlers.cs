using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.BatchOps;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Contracts.Notification;
using BankOps.Shared.Kernel.Abstractions;
using MediatR;

namespace BankOps.Modules.Notification.Application;

/// <summary>
/// Operasyonel olaylari dogru kisiye ulastirir.
/// <para>
/// Bu sinif, "kim neyi bilmeli" sorusunun TEK yeridir. Ledger bir hesabin bloke
/// edildigini duyurur; kimin haberdar edilecegine karar vermek onun isi degildir.
/// </para>
/// </summary>
internal sealed class OperationalNotificationHandlers(INotificationDispatcher dispatcher) :
    INotificationHandler<ApprovalRequestCreatedIntegrationEvent>,
    INotificationHandler<ApprovalGrantedIntegrationEvent>,
    INotificationHandler<ApprovalRejectedIntegrationEvent>,
    INotificationHandler<SuspiciousActivityDetectedIntegrationEvent>,
    INotificationHandler<AccountFrozenIntegrationEvent>,
    INotificationHandler<LoanApplicationDecidedIntegrationEvent>,
    INotificationHandler<EndOfDayCompletedIntegrationEvent>
{
    /// <summary>Yeni onay talebi -> yalnizca karar verebilecek role, o subede.</summary>
    public Task Handle(ApprovalRequestCreatedIntegrationEvent notification, CancellationToken cancellationToken) =>
        dispatcher.SendToRoleAsync(
            notification.RequiredRole,
            notification.BranchId,
            new NotificationMessage(
                NotificationKinds.ApprovalPending,
                "Onay bekleyen işlem",
                notification.Summary,
                notification.Amount >= 500_000m ? NotificationSeverity.Warning : NotificationSeverity.Info,
                "/approvals",
                notification.ApprovalRequestId),
            cancellationToken);

    /// <summary>Karar -> islemi baslatan kisiye (maker) geri bildirim.</summary>
    public Task Handle(ApprovalGrantedIntegrationEvent notification, CancellationToken cancellationToken) =>
        dispatcher.SendToUserAsync(
            notification.MakerUserId,
            new NotificationMessage(
                NotificationKinds.ApprovalDecided,
                "İşleminiz onaylandı",
                $"{notification.RequestType} talebiniz onaylandı." +
                (string.IsNullOrWhiteSpace(notification.Comment) ? string.Empty : $" Not: {notification.Comment}"),
                NotificationSeverity.Success,
                "/approvals",
                notification.ApprovalRequestId),
            cancellationToken);

    public Task Handle(ApprovalRejectedIntegrationEvent notification, CancellationToken cancellationToken) =>
        dispatcher.SendToUserAsync(
            notification.MakerUserId,
            new NotificationMessage(
                NotificationKinds.ApprovalDecided,
                "İşleminiz reddedildi",
                $"{notification.RequestType} talebiniz reddedildi. Gerekçe: {notification.Comment ?? "belirtilmedi"}",
                NotificationSeverity.Warning,
                "/approvals",
                notification.ApprovalRequestId),
            cancellationToken);

    /// <summary>Supheli islem -> tum uyum uzmanlarina (sube filtresi yok, merkezi fonksiyon).</summary>
    public Task Handle(SuspiciousActivityDetectedIntegrationEvent notification, CancellationToken cancellationToken) =>
        dispatcher.SendToRoleAsync(
            BankOpsRoles.ComplianceOfficer,
            branchId: null,
            new NotificationMessage(
                NotificationKinds.SuspiciousActivity,
                $"Şüpheli işlem: {notification.RuleName}",
                $"{notification.CaseNumber} — {notification.AccountNumber}: {notification.Description}",
                notification.Severity switch
                {
                    RiskSeverity.Critical or RiskSeverity.High => NotificationSeverity.Critical,
                    RiskSeverity.Medium => NotificationSeverity.Warning,
                    _ => NotificationSeverity.Info
                },
                "/compliance",
                notification.CaseId),
            cancellationToken);

    /// <summary>Hesap blokesi -> hem gise (islem yapamayacak) hem sube muduru bilmeli.</summary>
    public async Task Handle(AccountFrozenIntegrationEvent notification, CancellationToken cancellationToken)
    {
        var message = new NotificationMessage(
            NotificationKinds.AccountFrozen,
            "Hesap bloke edildi",
            $"{notification.AccountNumber} bloke edildi. Gerekçe: {notification.Reason}",
            NotificationSeverity.Critical,
            "/accounts",
            notification.AccountId);

        await dispatcher.SendToRoleAsync(BankOpsRoles.Teller, null, message, cancellationToken);
        await dispatcher.SendToRoleAsync(BankOpsRoles.BranchManager, null, message, cancellationToken);
    }

    public Task Handle(LoanApplicationDecidedIntegrationEvent notification, CancellationToken cancellationToken) =>
        dispatcher.SendToRoleAsync(
            BankOpsRoles.LoanOfficer,
            branchId: null,
            new NotificationMessage(
                NotificationKinds.LoanDecided,
                $"Kredi başvurusu {notification.Status}",
                $"{notification.ApplicationNumber}: {notification.Reason ?? notification.Status.ToString()}",
                notification.Status == LoanApplicationStatus.Rejected
                    ? NotificationSeverity.Warning
                    : NotificationSeverity.Success,
                "/loans",
                notification.ApplicationId),
            cancellationToken);

    /// <summary>Gun sonu -> operasyon (back-office) ekibine.</summary>
    public Task Handle(EndOfDayCompletedIntegrationEvent notification, CancellationToken cancellationToken) =>
        dispatcher.SendToRoleAsync(
            BankOpsRoles.BackOffice,
            branchId: null,
            new NotificationMessage(
                notification.Status == EndOfDayStatus.Completed
                    ? NotificationKinds.EndOfDayCompleted
                    : NotificationKinds.EndOfDayFailed,
                $"Gün sonu: {notification.Status}",
                $"{notification.BusinessDate:yyyy-MM-dd} — {notification.StepsExecuted} adım çalıştı, " +
                $"{notification.StepsFailed} hata, süre {notification.Duration.TotalSeconds:F1} sn.",
                notification.Status switch
                {
                    EndOfDayStatus.Completed => NotificationSeverity.Success,
                    EndOfDayStatus.CompletedWithWarnings => NotificationSeverity.Warning,
                    _ => NotificationSeverity.Critical
                },
                "/operations",
                notification.RunId),
            cancellationToken);
}
