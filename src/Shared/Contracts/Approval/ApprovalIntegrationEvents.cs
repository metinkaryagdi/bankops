using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Shared.Contracts.Approval;

/// <summary>
/// Bir modul onay TALEP ETTI. Talebin kendisi henuz yazilmadi; bu olay outbox'ta,
/// talebi doguran is islemiyle AYNI transaction'da durur.
/// <para>
/// KARAR NOTU: Onay talebinin senkron yazilmasi, cagiran modulun kendi kaydiyla iki ayri
/// transaction demekti — yani "onay talebi var ama karsiligi olan bloke/durum yok" (oksuz kayit)
/// ihtimali. Talebi bir integration event'e cevirmek bu ihtimali ortadan kaldirir: cagiran
/// modul once KENDI durumunu ve bu olayi tek transaction'da yazar, onay motoru olayi sonradan
/// isler. Sira tersine dondugu icin oksuz onay talebi yapisal olarak olusamaz.
/// </para>
/// <para>
/// <c>ApprovalRequestId</c> cagiran tarafta DETERMINISTIK uretilir (idempotency anahtarindan),
/// boylece cagiran modul kimligi hemen kullanabilir ve olayin ikinci kez teslimi ikinci bir
/// talep uretmez.
/// </para>
/// </summary>
public sealed record ApprovalRequestedIntegrationEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string Summary,
    string PayloadJson,
    Guid MakerUserId,
    string MakerRole,
    Guid? BranchId,
    decimal? Amount,
    string Currency,
    string RequiredRole,
    string? MatchedRuleCode,
    string? IdempotencyKey) : IntegrationEvent(BankOpsModules.Approval);

/// <summary>Yeni onay talebi olustu — Notification bunu ilgili checker'lara push eder.</summary>
public sealed record ApprovalRequestCreatedIntegrationEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string Summary,
    Guid MakerUserId,
    string RequiredRole,
    Guid? BranchId,
    decimal? Amount,
    string Currency) : IntegrationEvent(BankOpsModules.Approval);

/// <summary>
/// Onay verildi. Consumer modul (Ledger/Loan/Compliance) bu event'i <c>RequestType</c>'a gore
/// filtreleyip bekleyen islemi TAMAMLAR. Onay motoru consumer'in ne yapacagini bilmez.
/// </summary>
public sealed record ApprovalGrantedIntegrationEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string PayloadJson,
    Guid MakerUserId,
    Guid CheckerUserId,
    string CheckerRole,
    string? Comment) : IntegrationEvent(BankOpsModules.Approval);

/// <summary>Onay reddedildi. Consumer bekleyen islemi geri alir / bloke fonu serbest birakir.</summary>
public sealed record ApprovalRejectedIntegrationEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string PayloadJson,
    Guid MakerUserId,
    Guid CheckerUserId,
    string CheckerRole,
    string? Comment) : IntegrationEvent(BankOpsModules.Approval);

/// <summary>
/// Talep, kendisini olusturan kullanici tarafindan geri cekildi (checker karari DEGILDIR).
/// Consumer bekleyen islemi geri alir / bloke fonu serbest birakir — bu yuzden karar
/// event'leri gibi <see cref="PayloadJson"/> tasir.
/// </summary>
public sealed record ApprovalCancelledIntegrationEvent(
    Guid ApprovalRequestId,
    string RequestType,
    Guid ReferenceId,
    string PayloadJson,
    Guid MakerUserId,
    string Reason) : IntegrationEvent(BankOpsModules.Approval);
