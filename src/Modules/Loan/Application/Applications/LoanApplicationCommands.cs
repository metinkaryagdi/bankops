using BankOps.Modules.Loan.Application.Scoring;
using BankOps.Modules.Loan.Domain;
using BankOps.Modules.Loan.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Infrastructure.Serialization;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Loan.Application.Applications;

// ---------------------------------------------------------------------- 1) Basvuru olustur

public sealed record CreateLoanApplicationCommand(
    string CustomerName,
    string CustomerNationalId,
    decimal RequestedAmount,
    int TermMonths,
    decimal AnnualInterestRatePercent,
    decimal MonthlyIncome,
    decimal ExistingMonthlyDebt,
    string Purpose) : IRequest<Result<CreateLoanApplicationResponse>>;

public sealed record CreateLoanApplicationResponse(Guid ApplicationId, string ApplicationNumber);

public sealed class CreateLoanApplicationCommandValidator : AbstractValidator<CreateLoanApplicationCommand>
{
    public CreateLoanApplicationCommandValidator()
    {
        RuleFor(x => x.CustomerName).NotEmpty().MaximumLength(200);
        RuleFor(x => x.CustomerNationalId).NotEmpty().Length(11)
            .WithMessage("TC kimlik numarası 11 haneli olmalıdır.");
        RuleFor(x => x.RequestedAmount).GreaterThan(0m).LessThanOrEqualTo(5_000_000m);
        RuleFor(x => x.TermMonths).InclusiveBetween(3, 120);
        RuleFor(x => x.AnnualInterestRatePercent).InclusiveBetween(0m, 200m);
        RuleFor(x => x.MonthlyIncome).GreaterThan(0m);
        RuleFor(x => x.ExistingMonthlyDebt).GreaterThanOrEqualTo(0m);
        RuleFor(x => x.Purpose).NotEmpty().MaximumLength(500);
    }
}

internal sealed class CreateLoanApplicationCommandHandler(
    LoanDbContext dbContext,
    ICurrentUser currentUser,
    IClock clock)
    : IRequestHandler<CreateLoanApplicationCommand, Result<CreateLoanApplicationResponse>>
{
    public async Task<Result<CreateLoanApplicationResponse>> Handle(
        CreateLoanApplicationCommand request,
        CancellationToken cancellationToken)
    {
        if (currentUser.BranchId is null)
            return Result.Failure<CreateLoanApplicationResponse>(Error.Forbidden(
                "loan.branch_required", "Kredi başvurusu için kullanıcıya şube atanmış olmalıdır."));

        var year = clock.UtcNow.Year;
        var countThisYear = await dbContext.Applications
            .CountAsync(a => a.CreatedAtUtc.Year == year, cancellationToken);

        var applicationNumber = $"KRD-{year}-{countThisYear + 1:D5}";

        var created = LoanApplication.Create(
            applicationNumber,
            request.CustomerName,
            request.CustomerNationalId,
            request.RequestedAmount,
            "TRY",
            request.TermMonths,
            request.AnnualInterestRatePercent,
            request.MonthlyIncome,
            request.ExistingMonthlyDebt,
            request.Purpose,
            currentUser.BranchId.Value,
            currentUser.UserId,
            clock.UtcNow);

        if (created.IsFailure) return Result.Failure<CreateLoanApplicationResponse>(created.Error);

        dbContext.Applications.Add(created.Value);
        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new CreateLoanApplicationResponse(created.Value.Id, applicationNumber));
    }
}

// ---------------------------------------------------------------------- 2) Degerlendirmeye al

public sealed record SubmitLoanApplicationCommand(Guid ApplicationId) : IRequest<Result>;

internal sealed class SubmitLoanApplicationCommandHandler(
    LoanDbContext dbContext,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<SubmitLoanApplicationCommand, Result>
{
    public async Task<Result> Handle(SubmitLoanApplicationCommand request, CancellationToken cancellationToken)
    {
        var application = await dbContext.Applications
            .FirstOrDefaultAsync(a => a.Id == request.ApplicationId, cancellationToken);

        if (application is null)
            return Result.Failure(Error.NotFound("loan.not_found", "Kredi başvurusu bulunamadı."));

        var result = application.SubmitForReview(clock.UtcNow);
        if (result.IsFailure) return result;

        await eventBus.PublishAsync(new LoanApplicationSubmittedIntegrationEvent(
            application.Id, application.ApplicationNumber, application.CustomerName,
            application.RequestedAmount, application.Currency, application.TermMonths,
            application.BranchId, application.LoanOfficerId), cancellationToken);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success();
    }
}

// ---------------------------------------------------------------------- 3) Risk skorla

public sealed record ScoreLoanApplicationCommand(Guid ApplicationId) : IRequest<Result<LoanScoringResponse>>;

public sealed record LoanScoringResponse(
    int Score,
    string Grade,
    string Strategy,
    decimal DebtToIncomeRatio,
    decimal MonthlyInstallment,
    IReadOnlyList<string> Reasons,
    LoanApplicationStatus ResultingStatus);

internal sealed class ScoreLoanApplicationCommandHandler(
    LoanDbContext dbContext,
    IRiskScoringStrategy scoringStrategy,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<ScoreLoanApplicationCommand, Result<LoanScoringResponse>>
{
    public async Task<Result<LoanScoringResponse>> Handle(
        ScoreLoanApplicationCommand request,
        CancellationToken cancellationToken)
    {
        var application = await dbContext.Applications
            .FirstOrDefaultAsync(a => a.Id == request.ApplicationId, cancellationToken);

        if (application is null)
            return Result.Failure<LoanScoringResponse>(Error.NotFound("loan.not_found", "Kredi başvurusu bulunamadı."));

        var assessment = scoringStrategy.Score(new RiskScoringInput(
            application.RequestedAmount,
            application.TermMonths,
            application.AnnualInterestRatePercent,
            application.MonthlyIncome,
            application.ExistingMonthlyDebt));

        var reasonsJson = BankOpsJson.Serialize(assessment.Reasons);

        var scored = application.ApplyRiskAssessment(assessment, reasonsJson, clock.UtcNow);
        if (scored.IsFailure) return Result.Failure<LoanScoringResponse>(scored.Error);

        // Esik altindaki basvurular insan karari beklemeden reddedilir; gerekce skordan gelir.
        if (assessment.IsAutoReject)
        {
            var rejection = application.Reject(
                decidedByUserId: null,
                $"Risk skoru {assessment.Score} ({assessment.Grade}), otomatik red eşiği {RiskAssessment.AutoRejectThreshold}.",
                clock.UtcNow);

            if (rejection.IsFailure) return Result.Failure<LoanScoringResponse>(rejection.Error);
        }

        await eventBus.PublishAsync(new LoanRiskScoredIntegrationEvent(
            application.Id, application.ApplicationNumber, assessment.Score, assessment.Grade,
            assessment.Strategy, assessment.Reasons), cancellationToken);

        if (application.Status == LoanApplicationStatus.Rejected)
        {
            await eventBus.PublishAsync(new LoanApplicationDecidedIntegrationEvent(
                application.Id, application.ApplicationNumber, LoanApplicationStatus.Rejected,
                null, application.DecisionReason), cancellationToken);
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new LoanScoringResponse(
            assessment.Score, assessment.Grade, assessment.Strategy, assessment.DebtToIncomeRatio,
            application.MonthlyInstallment, assessment.Reasons, application.Status));
    }
}

// ---------------------------------------------------------------------- 4) Karara yonlendir

public sealed record RouteLoanForDecisionCommand(Guid ApplicationId) : IRequest<Result<LoanRoutingResponse>>;

public sealed record LoanRoutingResponse(
    LoanApplicationStatus Status,
    Guid? ApprovalRequestId,
    string? RequiredApproverRole);

/// <summary>Onay motoruna tasinan opak payload.</summary>
public sealed record LoanApprovalPayload(
    Guid ApplicationId,
    string ApplicationNumber,
    string CustomerName,
    decimal RequestedAmount,
    string Currency,
    int TermMonths,
    int RiskScore,
    string RiskGrade,
    Guid BranchId,
    Guid LoanOfficerId);

internal sealed class RouteLoanForDecisionCommandHandler(
    LoanDbContext dbContext,
    IApprovalService approvalService,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<RouteLoanForDecisionCommand, Result<LoanRoutingResponse>>
{
    public async Task<Result<LoanRoutingResponse>> Handle(
        RouteLoanForDecisionCommand request,
        CancellationToken cancellationToken)
    {
        var application = await dbContext.Applications
            .FirstOrDefaultAsync(a => a.Id == request.ApplicationId, cancellationToken);

        if (application is null)
            return Result.Failure<LoanRoutingResponse>(Error.NotFound("loan.not_found", "Kredi başvurusu bulunamadı."));

        if (application.Status != LoanApplicationStatus.RiskScored)
        {
            return Result.Failure<LoanRoutingResponse>(Error.Conflict(
                "loan.not_scored", $"Karara yönlendirme için başvuru 'RiskScored' durumunda olmalıdır (mevcut: {application.Status})."));
        }

        var payload = new LoanApprovalPayload(
            application.Id, application.ApplicationNumber, application.CustomerName,
            application.RequestedAmount, application.Currency, application.TermMonths,
            application.RiskScore ?? 0, application.RiskGrade ?? "-",
            application.BranchId, application.LoanOfficerId);

        var submission = new ApprovalSubmission(
            ApprovalRequestTypes.LoanApplication,
            application.Id,
            $"{application.ApplicationNumber} — {application.CustomerName}, " +
            $"{application.RequestedAmount:N2} {application.Currency}, {application.TermMonths} ay, " +
            $"risk {application.RiskScore}({application.RiskGrade})",
            BankOpsJson.Serialize(payload),
            application.LoanOfficerId,
            currentUser.Role,
            application.BranchId,
            application.RequestedAmount,
            application.Currency,
            $"loan:{application.Id}");

        var routing = await approvalService.SubmitAsync(submission, cancellationToken);
        if (routing.IsFailure) return Result.Failure<LoanRoutingResponse>(routing.Error);

        if (routing.Value.Outcome == ApprovalOutcome.AutoApproved)
        {
            // Esik altinda: kredi uzmaninin yetkisi yeterli, ayrica onay aranmaz.
            var approved = application.Approve(
                currentUser.UserId, "Eşik altında; ek onay gerekmedi.", clock.UtcNow);

            if (approved.IsFailure) return Result.Failure<LoanRoutingResponse>(approved.Error);

            await eventBus.PublishAsync(new LoanApplicationDecidedIntegrationEvent(
                application.Id, application.ApplicationNumber, LoanApplicationStatus.Approved,
                currentUser.UserId, application.DecisionReason), cancellationToken);

            await dbContext.SaveChangesAsync(cancellationToken);

            return Result.Success(new LoanRoutingResponse(LoanApplicationStatus.Approved, null, null));
        }

        var sent = application.SendToApproval(routing.Value.ApprovalRequestId!.Value, clock.UtcNow);
        if (sent.IsFailure) return Result.Failure<LoanRoutingResponse>(sent.Error);

        await dbContext.SaveChangesAsync(cancellationToken);

        return Result.Success(new LoanRoutingResponse(
            LoanApplicationStatus.PendingApproval,
            routing.Value.ApprovalRequestId,
            routing.Value.RequiredRole));
    }
}
