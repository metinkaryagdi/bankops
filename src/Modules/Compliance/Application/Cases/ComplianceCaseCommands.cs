using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Compliance.Application.Cases;

// ---------------------------------------------------------------------- Incelemeye al

public sealed record StartCaseReviewCommand(Guid CaseId) : IRequest<Result>;

internal sealed class StartCaseReviewCommandHandler(
    ComplianceDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<StartCaseReviewCommand, Result>
{
    public async Task<Result> Handle(StartCaseReviewCommand request, CancellationToken cancellationToken)
    {
        var @case = await dbContext.Cases.FirstOrDefaultAsync(c => c.Id == request.CaseId, cancellationToken);
        if (@case is null)
            return Result.Failure(Error.NotFound("compliance.case.not_found", "Şüphe kaydı bulunamadı."));

        var result = @case.AssignToReviewer(currentUser.UserId, clock.UtcNow);
        if (result.IsFailure) return result;

        await dbContext.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}

// ---------------------------------------------------------------------- Serbest birakma talebi

public sealed record RequestCaseReleaseCommand(Guid CaseId, string Notes) : IRequest<Result<CaseReleaseResponse>>;

public sealed record CaseReleaseResponse(
    ComplianceCaseStatus Status,
    Guid? ApprovalRequestId,
    string? RequiredApproverRole);

/// <summary>Onay motoruna tasinan opak payload.</summary>
public sealed record CaseReleasePayload(
    Guid CaseId,
    string CaseNumber,
    Guid AccountId,
    string AccountNumber,
    string RuleCode,
    string Notes,
    Guid RequestedByUserId);

public sealed class RequestCaseReleaseCommandValidator : AbstractValidator<RequestCaseReleaseCommand>
{
    public RequestCaseReleaseCommandValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Notes).NotEmpty().MinimumLength(10).MaximumLength(4000)
            .WithMessage("Serbest bırakma gerekçesi en az 10 karakter olmalıdır.");
    }
}

internal sealed class RequestCaseReleaseCommandHandler(
    ComplianceDbContext dbContext,
    IApprovalService approvalService,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<RequestCaseReleaseCommand, Result<CaseReleaseResponse>>
{
    public async Task<Result<CaseReleaseResponse>> Handle(
        RequestCaseReleaseCommand request,
        CancellationToken cancellationToken)
    {
        var @case = await dbContext.Cases.FirstOrDefaultAsync(c => c.Id == request.CaseId, cancellationToken);
        if (@case is null)
            return Result.Failure<CaseReleaseResponse>(Error.NotFound("compliance.case.not_found", "Şüphe kaydı bulunamadı."));

        var payload = new CaseReleasePayload(
            @case.Id, @case.CaseNumber, @case.AccountId, @case.AccountNumber,
            @case.RuleCode, request.Notes, currentUser.UserId);

        var submission = new ApprovalSubmission(
            ApprovalRequestTypes.ComplianceCaseRelease,
            @case.Id,
            $"{@case.CaseNumber} — {@case.AccountNumber} kaydının kapatılması ({@case.RuleName})",
            BankOpsJson.Serialize(payload),
            currentUser.UserId,
            currentUser.Role,
            BranchId: null, // Uyum merkezi bir fonksiyondur; sube kisiti uygulanmaz.
            @case.Amount,
            @case.Currency,
            $"compliance-release:{@case.Id}");

        var routing = await approvalService.SubmitAsync(submission, cancellationToken);
        if (routing.IsFailure) return Result.Failure<CaseReleaseResponse>(routing.Error);

        if (routing.Value.Outcome == ApprovalOutcome.AutoApproved)
        {
            var cleared = @case.Clear(currentUser.UserId, request.Notes, clock.UtcNow);
            if (cleared.IsFailure) return Result.Failure<CaseReleaseResponse>(cleared.Error);

            await eventBus.PublishAsync(new ComplianceCaseDecidedIntegrationEvent(
                @case.Id, @case.CaseNumber, @case.AccountId, ComplianceCaseStatus.Cleared,
                currentUser.UserId, request.Notes), cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);

            return Result.Success(new CaseReleaseResponse(ComplianceCaseStatus.Cleared, null, null));
        }

        var pending = @case.RequestRelease(routing.Value.ApprovalRequestId!.Value, request.Notes, clock.UtcNow);
        if (pending.IsFailure) return Result.Failure<CaseReleaseResponse>(pending.Error);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new CaseReleaseResponse(
            ComplianceCaseStatus.PendingRelease, routing.Value.ApprovalRequestId, routing.Value.RequiredRole));
    }
}

// ---------------------------------------------------------------------- Yukselt (hesabi bloke et)

public sealed record EscalateCaseCommand(Guid CaseId, string Notes) : IRequest<Result>;

public sealed class EscalateCaseCommandValidator : AbstractValidator<EscalateCaseCommand>
{
    public EscalateCaseCommandValidator()
    {
        RuleFor(x => x.CaseId).NotEmpty();
        RuleFor(x => x.Notes).NotEmpty().MinimumLength(10).MaximumLength(4000);
    }
}

/// <summary>
/// Yukseltme, hesabi bloke eder. Compliance bunu Ledger'in tablosuna yazarak degil,
/// <see cref="ILedgerService"/> sozlesmesi uzerinden yapar — modul siniri korunur.
/// </summary>
internal sealed class EscalateCaseCommandHandler(
    ComplianceDbContext dbContext,
    ILedgerService ledgerService,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus,
    ILogger<EscalateCaseCommandHandler> logger)
    : IRequestHandler<EscalateCaseCommand, Result>
{
    public async Task<Result> Handle(EscalateCaseCommand request, CancellationToken cancellationToken)
    {
        var @case = await dbContext.Cases.FirstOrDefaultAsync(c => c.Id == request.CaseId, cancellationToken);
        if (@case is null)
            return Result.Failure(Error.NotFound("compliance.case.not_found", "Şüphe kaydı bulunamadı."));

        var escalated = @case.Escalate(currentUser.UserId, request.Notes, clock.UtcNow);
        if (escalated.IsFailure) return escalated;

        var freeze = await ledgerService.FreezeAccountAsync(new FreezeAccountRequest(
            RequestId: $"compliance-freeze:{@case.Id}",
            AccountId: @case.AccountId,
            Reason: $"{@case.CaseNumber} ({@case.RuleName}): {request.Notes}",
            RequestedByUserId: currentUser.UserId,
            RequestedByModule: BankOpsModules.Compliance), cancellationToken);

        if (freeze.IsFailure)
        {
            logger.LogError("Hesap bloke edilemedi, yükseltme geri alındı: {Error}", freeze.Error);
            return freeze;
        }

        await eventBus.PublishAsync(new ComplianceCaseDecidedIntegrationEvent(
            @case.Id, @case.CaseNumber, @case.AccountId, ComplianceCaseStatus.Escalated,
            currentUser.UserId, request.Notes), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}

// ---------------------------------------------------------------------- Onay kararlarini uygula

internal sealed class CaseReleaseApprovalHandler(
    ComplianceDbContext dbContext,
    IClock clock,
    IEventBus eventBus,
    ILogger<CaseReleaseApprovalHandler> logger)
    : INotificationHandler<ApprovalGrantedIntegrationEvent>,
      INotificationHandler<ApprovalRejectedIntegrationEvent>
{
    public async Task Handle(ApprovalGrantedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        if (notification.RequestType != ApprovalRequestTypes.ComplianceCaseRelease) return;

        var payload = BankOpsJson.Deserialize<CaseReleasePayload>(notification.PayloadJson);
        if (payload is null) return;

        var @case = await dbContext.Cases.FirstOrDefaultAsync(c => c.Id == payload.CaseId, cancellationToken);
        if (@case is null) return;

        var cleared = @case.Clear(notification.CheckerUserId, notification.Comment ?? payload.Notes, clock.UtcNow);
        if (cleared.IsFailure)
        {
            logger.LogWarning("Şüphe kaydı kapatılamadı: {Error}", cleared.Error);
            return;
        }

        await eventBus.PublishAsync(new ComplianceCaseDecidedIntegrationEvent(
            @case.Id, @case.CaseNumber, @case.AccountId, ComplianceCaseStatus.Cleared,
            notification.CheckerUserId, @case.ReviewNotes), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task Handle(ApprovalRejectedIntegrationEvent notification, CancellationToken cancellationToken)
    {
        if (notification.RequestType != ApprovalRequestTypes.ComplianceCaseRelease) return;

        var payload = BankOpsJson.Deserialize<CaseReleasePayload>(notification.PayloadJson);
        if (payload is null) return;

        var @case = await dbContext.Cases.FirstOrDefaultAsync(c => c.Id == payload.CaseId, cancellationToken);
        if (@case is null) return;

        @case.ReturnToReview(notification.Comment ?? "Gerekçe belirtilmedi.", clock.UtcNow);
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
