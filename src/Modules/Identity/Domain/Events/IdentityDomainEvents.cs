using BankOps.Shared.Kernel.Events;

namespace BankOps.Modules.Identity.Domain.Events;

public sealed record UserCreatedDomainEvent(Guid UserId, string UserName, string Role, Guid? BranchId) : DomainEvent;

public sealed record UserLoggedInDomainEvent(Guid UserId, string UserName, string Role, Guid? BranchId) : DomainEvent;

public sealed record UserLockedOutDomainEvent(Guid UserId, string UserName, DateTimeOffset LockedUntilUtc) : DomainEvent;

public sealed record UserRoleChangedDomainEvent(
    Guid UserId,
    string UserName,
    string PreviousRole,
    string NewRole,
    Guid? BranchId) : DomainEvent;

public sealed record UserDeactivatedDomainEvent(Guid UserId, string UserName) : DomainEvent;

/// <summary>
/// Admin baskasinin sifresini sifirladi. EventType otomatik olarak <c>Identity.PasswordReset</c>
/// olur (bkz. <c>DomainEventAuditHandler</c>) — gorevler ayriligi acisindan kim yaptigi
/// (ICurrentUser) audit tarafindan ayrica taşınır, bu kayit YALNIZCA kimin etkilendigini tasir.
/// </summary>
public sealed record PasswordResetDomainEvent(Guid UserId, string UserName) : DomainEvent;
