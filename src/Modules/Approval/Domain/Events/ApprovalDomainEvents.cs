using BankOps.Shared.Kernel.Events;

namespace BankOps.Modules.Approval.Domain.Events;

public sealed record ApprovalRequestCreatedDomainEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string Summary,
    Guid MakerUserId,
    string RequiredRole,
    Guid? BranchId,
    decimal? Amount,
    string Currency) : DomainEvent;

public sealed record ApprovalRequestApprovedDomainEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string PayloadJson,
    Guid MakerUserId,
    Guid CheckerUserId,
    string CheckerRole,
    string? Comment) : DomainEvent;

public sealed record ApprovalRequestRejectedDomainEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string PayloadJson,
    Guid MakerUserId,
    Guid CheckerUserId,
    string CheckerRole,
    string? Comment) : DomainEvent;

public sealed record ApprovalRequestCancelledDomainEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string Reason) : DomainEvent;
