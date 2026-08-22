using BankOps.Modules.Approval.Domain.Events;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Approval.Domain;

/// <summary>
/// Maker-checker onay talebi. <b>Domain-agnostiktir</b>: Ledger'i, Loan'u ya da Compliance'i
/// tanimaz. Onaya sunulan isin icerigi <see cref="PayloadJson"/> icinde OPAK olarak tasinir;
/// karar verildiginde bu payload aynen consumer'a geri verilir.
/// <para>
/// Motorun bildigi tek sey sudur: kim istedi (maker), kim karar verebilir (requiredRole),
/// karar ne oldu. Bu sayede yeni bir onay tipi eklemek BU MODULDE hicbir degisiklik gerektirmez.
/// </para>
/// </summary>
public sealed class ApprovalRequest : AggregateRoot<Guid>
{
    private ApprovalRequest() { }

    private ApprovalRequest(
        Guid id,
        string requestType,
        Guid referenceId,
        string summary,
        string payloadJson,
        Guid makerUserId,
        string makerRole,
        Guid? branchId,
        decimal? amount,
        string currency,
        string requiredRole,
        string? matchedRuleCode,
        string? idempotencyKey,
        DateTimeOffset createdAtUtc) : base(id)
    {
        RequestType = requestType;
        ReferenceId = referenceId;
        Summary = summary;
        PayloadJson = payloadJson;
        MakerUserId = makerUserId;
        MakerRole = makerRole;
        BranchId = branchId;
        Amount = amount;
        Currency = currency;
        RequiredRole = requiredRole;
        MatchedRuleCode = matchedRuleCode;
        IdempotencyKey = idempotencyKey;
        CreatedAtUtc = createdAtUtc;
        Status = ApprovalStatus.Pending;
    }

    public string RequestType { get; private set; } = null!;

    /// <summary>Consumer'in kendi tarafindaki kaydin kimligi (ornegin ledger TransactionId).</summary>
    public Guid ReferenceId { get; private set; }

    public string Summary { get; private set; } = null!;

    public string PayloadJson { get; private set; } = null!;

    public Guid MakerUserId { get; private set; }

    public string MakerRole { get; private set; } = null!;

    public Guid? BranchId { get; private set; }

    public decimal? Amount { get; private set; }

    public string Currency { get; private set; } = Money.DefaultCurrency;

    public string RequiredRole { get; private set; } = null!;

    public string? MatchedRuleCode { get; private set; }

    public string? IdempotencyKey { get; private set; }

    public ApprovalStatus Status { get; private set; }

    public DateTimeOffset CreatedAtUtc { get; private set; }

    public DateTimeOffset? DecidedAtUtc { get; private set; }

    public Guid? CheckerUserId { get; private set; }

    public string? CheckerRole { get; private set; }

    public string? DecisionComment { get; private set; }

    public bool IsPending => Status == ApprovalStatus.Pending;

    /// <summary>
    /// Talebi olusturur. <paramref name="id"/> DISARIDAN verilir: talep, onu isteyen modulun
    /// transaction'inda deterministik olarak uretilir (bkz. <c>ApprovalRequestedIntegrationEvent</c>),
    /// boylece isteyen taraf kimligi hemen kullanabilir ve olayin tekrar teslimi ikinci bir
    /// talep uretmez.
    /// </summary>
    public static ApprovalRequest Create(
        Guid id,
        string requestType,
        Guid referenceId,
        string summary,
        string payloadJson,
        Guid makerUserId,
        string makerRole,
        Guid? branchId,
        decimal? amount,
        string currency,
        string requiredRole,
        string? matchedRuleCode,
        string? idempotencyKey,
        DateTimeOffset createdAtUtc)
    {
        var request = new ApprovalRequest(
            id, requestType, referenceId, summary, payloadJson, makerUserId, makerRole,
            branchId, amount, currency, requiredRole, matchedRuleCode, idempotencyKey, createdAtUtc);

        request.Raise(new ApprovalRequestCreatedDomainEvent(
            request.Id, requestType, referenceId, summary, makerUserId, requiredRole, branchId, amount, currency));

        return request;
    }

    /// <summary>
    /// GOREVLER AYRILIGI (segregation of duties) — bu projedeki en onemli tek kural.
    /// Islemi baslatan kisi ayni islemi onaylayamaz. Kontrol UI'da ya da controller'da degil,
    /// aggregate'in kendisinde: hangi yoldan gelinirse gelinsin atlanamaz.
    /// </summary>
    public Result Approve(
        Guid checkerUserId,
        string checkerRole,
        Guid? checkerBranchId,
        string? comment,
        DateTimeOffset nowUtc)
    {
        var check = EnsureCanDecide(checkerUserId, checkerRole, checkerBranchId);
        if (check.IsFailure) return check;

        Status = ApprovalStatus.Approved;
        CheckerUserId = checkerUserId;
        CheckerRole = checkerRole;
        DecisionComment = comment;
        DecidedAtUtc = nowUtc;

        Raise(new ApprovalRequestApprovedDomainEvent(
            Id, RequestType, ReferenceId, PayloadJson, MakerUserId, checkerUserId, checkerRole, comment));

        return Result.Success();
    }

    public Result Reject(
        Guid checkerUserId,
        string checkerRole,
        Guid? checkerBranchId,
        string? comment,
        DateTimeOffset nowUtc)
    {
        var check = EnsureCanDecide(checkerUserId, checkerRole, checkerBranchId);
        if (check.IsFailure) return check;

        if (string.IsNullOrWhiteSpace(comment))
        {
            return Result.Failure(Error.Validation(
                "approval.rejection_reason_required", "Red kararinda gerekce zorunludur."));
        }

        Status = ApprovalStatus.Rejected;
        CheckerUserId = checkerUserId;
        CheckerRole = checkerRole;
        DecisionComment = comment;
        DecidedAtUtc = nowUtc;

        Raise(new ApprovalRequestRejectedDomainEvent(
            Id, RequestType, ReferenceId, PayloadJson, MakerUserId, checkerUserId, checkerRole, comment));

        return Result.Success();
    }

    /// <summary>
    /// Talebi olusturan kullanici kendi talebini geri ceker. Checker karari DEGILDIR:
    /// talep onaylanmaz ya da reddedilmez, hic karara baglanmadan dusurulur.
    /// <para>
    /// Kural burada durur: yalnizca MAKER geri cekebilir. Bir baskasinin talebini dusurmek,
    /// gorevler ayriligini dolanmanin sessiz bir yolu olurdu (rakip talebi dusurup yenisini
    /// kendi acmak gibi).
    /// </para>
    /// </summary>
    public Result Withdraw(Guid requestedByUserId, string reason, DateTimeOffset nowUtc)
    {
        if (!IsPending)
        {
            return Result.Failure(Error.Conflict(
                "approval.already_decided", $"Talep zaten sonuclanmis: {Status}."));
        }

        if (requestedByUserId != MakerUserId)
        {
            return Result.Failure(Error.Forbidden(
                "approval.withdraw_not_maker",
                "Bir talebi yalnizca onu olusturan kullanici geri cekebilir."));
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Result.Failure(Error.Validation(
                "approval.withdraw_reason_required", "Geri cekme gerekcesi zorunludur."));
        }

        Status = ApprovalStatus.Cancelled;
        DecisionComment = reason;
        DecidedAtUtc = nowUtc;

        Raise(new ApprovalRequestCancelledDomainEvent(Id, RequestType, ReferenceId, reason));
        return Result.Success();
    }

    private Result EnsureCanDecide(Guid checkerUserId, string checkerRole, Guid? checkerBranchId)
    {
        if (!IsPending)
        {
            return Result.Failure(Error.Conflict(
                "approval.already_decided", $"Talep zaten sonuclanmis: {Status}."));
        }

        if (checkerUserId == MakerUserId)
        {
            return Result.Failure(Error.Forbidden(
                "approval.segregation_of_duties",
                "Gorevler ayriligi: islemi baslatan kullanici ayni islemi onaylayamaz."));
        }

        var roleMatches = string.Equals(checkerRole, RequiredRole, StringComparison.Ordinal)
                          || string.Equals(checkerRole, BankOpsRoles.Admin, StringComparison.Ordinal);

        if (!roleMatches)
        {
            return Result.Failure(Error.Forbidden(
                "approval.insufficient_role",
                $"Bu talep '{RequiredRole}' rolu tarafindan karara baglanmalidir."));
        }

        // Sube bazli talepler sube disindan onaylanamaz (Admin haric).
        if (BranchId is not null
            && !string.Equals(checkerRole, BankOpsRoles.Admin, StringComparison.Ordinal)
            && checkerBranchId != BranchId)
        {
            return Result.Failure(Error.Forbidden(
                "approval.branch_mismatch", "Bu talep baska bir subeye ait; karar verme yetkiniz yok."));
        }

        return Result.Success();
    }
}
