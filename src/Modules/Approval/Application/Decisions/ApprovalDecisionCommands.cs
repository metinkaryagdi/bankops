using BankOps.Modules.Approval.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Approval.Application.Decisions;

public sealed record ApproveRequestCommand(Guid ApprovalRequestId, string? Comment) : IRequest<Result>;

public sealed record RejectRequestCommand(Guid ApprovalRequestId, string Comment) : IRequest<Result>;

/// <summary>Talebi olusturan kullanicinin kendi talebini geri cekmesi.</summary>
public sealed record WithdrawRequestCommand(Guid ApprovalRequestId, string Reason) : IRequest<Result>;

public sealed class WithdrawRequestCommandValidator : AbstractValidator<WithdrawRequestCommand>
{
    public WithdrawRequestCommandValidator()
    {
        RuleFor(x => x.ApprovalRequestId).NotEmpty();
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);
    }
}

public sealed class RejectRequestCommandValidator : AbstractValidator<RejectRequestCommand>
{
    public RejectRequestCommandValidator()
    {
        RuleFor(x => x.ApprovalRequestId).NotEmpty();
        RuleFor(x => x.Comment).NotEmpty().MaximumLength(1000)
            .WithMessage("Red kararında gerekçe zorunludur.");
    }
}

internal sealed class ApproveRequestCommandHandler(
    ApprovalDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<ApproveRequestCommand, Result>
{
    public async Task<Result> Handle(ApproveRequestCommand request, CancellationToken cancellationToken)
    {
        var approvalRequest = await dbContext.Requests
            .FirstOrDefaultAsync(r => r.Id == request.ApprovalRequestId, cancellationToken);

        if (approvalRequest is null)
            return Result.Failure(Error.NotFound("approval.not_found", "Onay talebi bulunamadı."));

        // Maker != checker kontrolu aggregate'in icindedir; burada sadece cagriliyor.
        var decision = approvalRequest.Approve(
            currentUser.UserId, currentUser.Role, currentUser.BranchId, request.Comment, clock.UtcNow);

        if (decision.IsFailure) return decision;

        // Consumer modul (Ledger/Loan/Compliance) bu event'i dinleyip isini tamamlar.
        // Olay, kararla AYNI transaction'da outbox'a yazilir: "onaylandi ama transfer hic
        // gerceklesmedi" durumu artik bir sureç cokmesiyle bile olusamaz.
        await eventBus.PublishAsync(new ApprovalGrantedIntegrationEvent(
            approvalRequest.Id, approvalRequest.RequestType, approvalRequest.ReferenceId,
            approvalRequest.PayloadJson, approvalRequest.MakerUserId, currentUser.UserId,
            currentUser.Role, request.Comment), cancellationToken);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(Error.Conflict(
                "approval.concurrent_decision",
                "Bu talep siz bakarken başka bir kullanıcı tarafından karara bağlandı. Sayfayı yenileyin."));
        }

        return Result.Success();
    }
}

internal sealed class RejectRequestCommandHandler(
    ApprovalDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<RejectRequestCommand, Result>
{
    public async Task<Result> Handle(RejectRequestCommand request, CancellationToken cancellationToken)
    {
        var approvalRequest = await dbContext.Requests
            .FirstOrDefaultAsync(r => r.Id == request.ApprovalRequestId, cancellationToken);

        if (approvalRequest is null)
            return Result.Failure(Error.NotFound("approval.not_found", "Onay talebi bulunamadı."));

        var decision = approvalRequest.Reject(
            currentUser.UserId, currentUser.Role, currentUser.BranchId, request.Comment, clock.UtcNow);

        if (decision.IsFailure) return decision;

        await eventBus.PublishAsync(new ApprovalRejectedIntegrationEvent(
            approvalRequest.Id, approvalRequest.RequestType, approvalRequest.ReferenceId,
            approvalRequest.PayloadJson, approvalRequest.MakerUserId, currentUser.UserId,
            currentUser.Role, request.Comment), cancellationToken);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(Error.Conflict(
                "approval.concurrent_decision",
                "Bu talep siz bakarken başka bir kullanıcı tarafından karara bağlandı. Sayfayı yenileyin."));
        }

        return Result.Success();
    }
}

/// <summary>
/// Talebi olusturan kullanici onu geri ceker. Consumer modul (Ledger) yayinlanan
/// <see cref="ApprovalCancelledIntegrationEvent"/> ile blokeyi serbest birakir.
/// </summary>
internal sealed class WithdrawRequestCommandHandler(
    ApprovalDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<WithdrawRequestCommand, Result>
{
    public async Task<Result> Handle(WithdrawRequestCommand request, CancellationToken cancellationToken)
    {
        var approvalRequest = await dbContext.Requests
            .FirstOrDefaultAsync(r => r.Id == request.ApprovalRequestId, cancellationToken);

        if (approvalRequest is null)
            return Result.Failure(Error.NotFound("approval.not_found", "Onay talebi bulunamadı."));

        // "Yalnizca maker geri cekebilir" kurali aggregate'in icindedir.
        var withdrawal = approvalRequest.Withdraw(currentUser.UserId, request.Reason, clock.UtcNow);
        if (withdrawal.IsFailure) return withdrawal;

        await eventBus.PublishAsync(new ApprovalCancelledIntegrationEvent(
            approvalRequest.Id, approvalRequest.RequestType, approvalRequest.ReferenceId,
            approvalRequest.PayloadJson, approvalRequest.MakerUserId, request.Reason), cancellationToken);

        try
        {
            await dbContext.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(Error.Conflict(
                "approval.concurrent_decision",
                "Bu talep siz bakarken karara bağlandı; artık geri çekilemez."));
        }

        return Result.Success();
    }
}
