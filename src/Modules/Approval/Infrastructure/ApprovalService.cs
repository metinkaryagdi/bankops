using BankOps.Modules.Approval.Application;
using BankOps.Modules.Approval.Domain;
using BankOps.Modules.Approval.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using Microsoft.EntityFrameworkCore;

namespace BankOps.Modules.Approval.Infrastructure;

/// <summary>
/// <see cref="IApprovalService"/> implementasyonu. Ledger, Loan ve Compliance bu sinifi degil,
/// sozlesmedeki arayuzu gorur.
/// </summary>
internal sealed class ApprovalService(
    ApprovalDbContext dbContext,
    ApprovalPolicy policy,
    IEventBus eventBus)
    : IApprovalService
{
    /// <summary>
    /// Onay talebini KUYRUKLAR — burada hicbir sey veritabanina yazilmaz.
    /// <para>
    /// KARAR NOTU (P0.2): Once talep yazip sonra cagiranin kendi kaydini yazmak iki ayri
    /// transaction demekti; ikincisi patlarsa "oksuz onay talebi" kaliyordu. Telafi edici
    /// <c>CancelAsync</c> bunu "en iyi caba" ile kapatiyordu ama telafi de patlayabilirdi.
    /// </para>
    /// <para>
    /// Yeni sira: cagiran modul KENDI durumunu (Marten blokesi, kredi durumu, suphe kaydi)
    /// ve bu talebi TEK transaction'da yazar; onay motoru talebi outbox'tan sonradan isler.
    /// Boylece oksuz talep yapisal olarak olusamaz — telafi mekanizmasina gerek kalmaz.
    /// Bedeli: talep, cagriya yanit dondugu anda kuyrukta gorunmeyebilir (milisaniyeler).
    /// </para>
    /// </summary>
    public async Task<Result<ApprovalRoutingResult>> SubmitAsync(
        ApprovalSubmission submission,
        CancellationToken cancellationToken = default)
    {
        var rule = await policy.ResolveAsync(
            submission.RequestType, submission.Amount, submission.Currency, cancellationToken);

        if (rule is null)
        {
            // Esik altinda: onay gerekmiyor, cagiran islemi hemen tamamlayabilir.
            return Result.Success(new ApprovalRoutingResult(ApprovalOutcome.AutoApproved, null, null, null));
        }

        // Kimlik deterministiktir: cagiran taraf onu hemen dondurebilir, olayin ikinci kez
        // teslimi ise ayni kimlige duser ve tuketici tarafinda tekrar yaratmaz.
        var approvalRequestId = ResolveRequestId(submission);

        await eventBus.PublishAsync(new ApprovalRequestedIntegrationEvent(
            approvalRequestId,
            submission.RequestType,
            submission.ReferenceId,
            submission.Summary,
            submission.PayloadJson,
            submission.MakerUserId,
            submission.MakerRole,
            submission.BranchId,
            submission.Amount,
            submission.Currency,
            rule.RequiredRole,
            rule.Code,
            submission.IdempotencyKey), cancellationToken);

        return Result.Success(new ApprovalRoutingResult(
            ApprovalOutcome.PendingApproval, approvalRequestId, rule.RequiredRole, rule.Code));
    }

    private static Guid ResolveRequestId(ApprovalSubmission submission) =>
        string.IsNullOrWhiteSpace(submission.IdempotencyKey)
            ? Guid.NewGuid()
            : DeterministicGuid.From("approval.request", $"{submission.RequestType}:{submission.IdempotencyKey}");

    public async Task<Result<ApprovalStatusInfo>> GetStatusAsync(
        Guid approvalRequestId,
        CancellationToken cancellationToken = default)
    {
        var request = await dbContext.Requests
            .AsNoTracking()
            .FirstOrDefaultAsync(r => r.Id == approvalRequestId, cancellationToken);

        return request is null
            ? Result.Failure<ApprovalStatusInfo>(Error.NotFound("approval.not_found", "Onay talebi bulunamadı."))
            : Result.Success(new ApprovalStatusInfo(
                request.Id, request.RequestType, request.ReferenceId, request.Status, request.MakerUserId,
                request.CheckerUserId, request.RequiredRole, request.CreatedAtUtc, request.DecidedAtUtc,
                request.DecisionComment));
    }

    public async Task<Result<ApprovalRequirementInfo>> EvaluateRequirementAsync(
        string requestType,
        decimal? amount,
        string currency,
        CancellationToken cancellationToken = default) =>
        Result.Success(await policy.EvaluateAsync(requestType, amount, currency, cancellationToken));
}
