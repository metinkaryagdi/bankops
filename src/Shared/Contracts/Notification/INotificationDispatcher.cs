namespace BankOps.Shared.Contracts.Notification;

/// <summary>
/// Gercek zamanli bildirim gonderme yuzeyi. Notification modulu SignalR ile implemente eder;
/// cagiran modul SignalR'i BILMEZ.
/// </summary>
public interface INotificationDispatcher
{
    /// <summary>Belirli bir role (istege bagli sube filtresiyle) yayin yapar.</summary>
    Task SendToRoleAsync(
        string role,
        Guid? branchId,
        NotificationMessage message,
        CancellationToken cancellationToken = default);

    Task SendToUserAsync(
        Guid userId,
        NotificationMessage message,
        CancellationToken cancellationToken = default);

    Task BroadcastAsync(NotificationMessage message, CancellationToken cancellationToken = default);
}

public enum NotificationSeverity
{
    Info = 0,
    Success = 1,
    Warning = 2,
    Critical = 3
}

public sealed record NotificationMessage(
    string Kind,
    string Title,
    string Body,
    NotificationSeverity Severity = NotificationSeverity.Info,
    string? DeepLink = null,
    Guid? ReferenceId = null)
{
    public DateTimeOffset CreatedAtUtc { get; init; } = DateTimeOffset.UtcNow;
}

public static class NotificationKinds
{
    public const string ApprovalPending = "approval.pending";
    public const string ApprovalDecided = "approval.decided";
    public const string SuspiciousActivity = "compliance.suspicious";
    public const string EndOfDayCompleted = "batch.eod-completed";
    public const string EndOfDayFailed = "batch.eod-failed";
    public const string LoanDecided = "loan.decided";
    public const string AccountFrozen = "ledger.account-frozen";
    public const string OutboxDeadLetter = "batch.outbox-dead-letter";
}
