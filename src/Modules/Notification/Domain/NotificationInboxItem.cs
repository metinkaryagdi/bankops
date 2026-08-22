using BankOps.Shared.Contracts.Notification;
using BankOps.Shared.Kernel.Primitives;

namespace BankOps.Modules.Notification.Domain;

/// <summary>
/// Bir kullanicinin gelen kutusundaki tek bildirim.
/// <para>
/// KARAR NOTU: Bildirim, kaynagi olan is kaydinin (onay talebi, suphe dosyasi) KOPYASI
/// degildir; "su kullanici su anda haberdar edildi mi" sorusunun cevabidir. Bu yuzden
/// yalnizca gosterim alanlari ve okundu bilgisi tutulur — durum takibi hala sahibi olan
/// modulun isidir ve <see cref="DeepLink"/> oraya goturur.
/// </para>
/// </summary>
public sealed class NotificationInboxItem : Entity<Guid>
{
    private NotificationInboxItem() { }

    private NotificationInboxItem(
        Guid id,
        Guid userId,
        string dedupeKey,
        string kind,
        string title,
        string body,
        NotificationSeverity severity,
        string? deepLink,
        Guid? referenceId,
        DateTimeOffset createdAtUtc) : base(id)
    {
        UserId = userId;
        DedupeKey = dedupeKey;
        Kind = kind;
        Title = title;
        Body = body;
        Severity = severity;
        DeepLink = deepLink;
        ReferenceId = referenceId;
        CreatedAtUtc = createdAtUtc;
    }

    public Guid UserId { get; private set; }

    /// <summary>
    /// Ayni olayin ikinci kez teslim edilmesine karsi benzersizlik anahtari.
    /// Outbox teslimi "en az bir kez"dir; tuketici idempotent olmak ZORUNDADIR.
    /// </summary>
    public string DedupeKey { get; private set; } = string.Empty;

    public string Kind { get; private set; } = string.Empty;

    public string Title { get; private set; } = string.Empty;

    public string Body { get; private set; } = string.Empty;

    public NotificationSeverity Severity { get; private set; }

    public string? DeepLink { get; private set; }

    /// <summary>Kaynak kaydin kimligi (onay talebi, suphe dosyasi, gun sonu calismasi...).</summary>
    public Guid? ReferenceId { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? ReadAtUtc { get; private set; }

    public bool IsRead => ReadAtUtc is not null;

    public static NotificationInboxItem For(
        Guid userId,
        string dedupeKey,
        NotificationMessage message,
        DateTimeOffset createdAtUtc) =>
        new(
            Guid.NewGuid(),
            userId,
            dedupeKey,
            message.Kind,
            message.Title,
            message.Body,
            message.Severity,
            message.DeepLink,
            message.ReferenceId,
            createdAtUtc);

    /// <summary>Okundu isaretleme tekrar edilebilir: ilk okuma zamani korunur.</summary>
    public void MarkRead(DateTimeOffset nowUtc) => ReadAtUtc ??= nowUtc;
}
