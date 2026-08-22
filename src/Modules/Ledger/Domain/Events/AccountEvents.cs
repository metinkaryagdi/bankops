using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Domain.Events;

/// <summary>
/// DEFTERIN DOGRULUK KAYNAGI. Bu tipler Marten event store'unda KALICI olarak saklanir.
/// <para>
/// KURAL: Bir event uretime ciktiktan sonra ALANI SILINEMEZ / TIPI DEGISTIRILEMEZ.
/// Yeni bilgi gerekiyorsa nullable alan eklenir veya yeni bir event tipi tanimlanir.
/// </para>
/// <para>
/// TASARIM: Event'ler KENDINI ANLATIR — <c>AccountNumber</c> ve <c>BranchId</c> gibi alanlar
/// bilincli olarak kopyalanir. Boylece projeksiyonlar ve denetim kaydi baska bir tabloya
/// bakmak zorunda kalmaz; event'in o andaki gercegi kendi icinde donar.
/// </para>
/// </summary>
public interface IAccountEvent
{
    Guid AccountId { get; }
}

/// <summary>Para hareketi ureten event'lerin ortak yuzeyi (projeksiyon ve mutabakat icin).</summary>
public interface IMovementEvent : IAccountEvent
{
    string AccountNumber { get; }

    Guid BranchId { get; }

    Guid TransactionId { get; }

    decimal Amount { get; }

    string Currency { get; }

    DateTimeOffset OccurredAtUtc { get; }
}

public sealed record AccountOpened(
    Guid AccountId,
    string AccountNumber,
    string OwnerName,
    AccountKind Kind,
    string Currency,
    Guid BranchId,
    string? GlCode,
    decimal AnnualInterestRatePercent,
    Guid OpenedByUserId,
    DateTimeOffset OccurredAtUtc) : IAccountEvent;

public sealed record FundsDeposited(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    decimal Amount,
    string Currency,
    Guid CounterpartyAccountId,
    string CounterpartyDescriptor,
    string Reference,
    Guid InitiatedByUserId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

public sealed record FundsWithdrawn(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    decimal Amount,
    string Currency,
    Guid CounterpartyAccountId,
    string CounterpartyDescriptor,
    string Reference,
    Guid InitiatedByUserId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

/// <summary>Transferin KAYNAK bacagi (borc). Para bu event ile hesaptan cikar.</summary>
public sealed record TransferInitiated(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    Guid ToAccountId,
    string ToAccountNumber,
    decimal Amount,
    string Currency,
    string Reference,
    Guid InitiatedByUserId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

/// <summary>Transferin HEDEF bacagi (alacak). Kaynak bacagiyla AYNI TransactionId'yi tasir.</summary>
public sealed record TransferCompleted(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    Guid FromAccountId,
    string FromAccountNumber,
    decimal Amount,
    string Currency,
    string Reference,
    Guid InitiatedByUserId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

/// <summary>
/// Esik ustu transfer maker-checker kuyruguna dustu. DEFTER BAKIYESI DEGISMEZ;
/// tutar "bloke" olarak izlenir ve kullanilabilir bakiye duser.
/// </summary>
public sealed record TransferHeldForApproval(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    Guid ApprovalRequestId,
    Guid ToAccountId,
    string ToAccountNumber,
    decimal Amount,
    string Currency,
    string Reference,
    Guid InitiatedByUserId,
    DateTimeOffset OccurredAtUtc) : IAccountEvent;

/// <summary>Onay reddedildi veya iptal edildi — bloke tutar serbest birakilir.</summary>
public sealed record TransferRejected(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    Guid ApprovalRequestId,
    decimal Amount,
    string Currency,
    string Reason,
    Guid DecidedByUserId,
    DateTimeOffset OccurredAtUtc) : IAccountEvent;

public sealed record InterestAccrued(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    decimal Amount,
    string Currency,
    decimal AnnualRatePercent,
    DateOnly ForBusinessDate,
    Guid CounterpartyAccountId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

/// <summary>Baska bir modulun tetikledigi alacak kaydi (ornegin kredi kullandirimi).</summary>
public sealed record ExternalCreditPosted(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    decimal Amount,
    string Currency,
    string SourceModule,
    string Reason,
    Guid CounterpartyAccountId,
    Guid InitiatedByUserId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

/// <summary>
/// Genel muhasebe (GL) hesabinin kayit bacagi. Musteri hesaplarindaki event'ler islemin
/// ANLAMINI tasir (yatirma/cekme/transfer); GL bacagi ise sadece YONU tasir, cunku
/// ayni GL hesabi cok farkli islem tiplerinin karsi bacagi olabilir.
/// </summary>
public sealed record GeneralLedgerPosted(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    AccountKind Kind,
    PostingSide Side,
    decimal Amount,
    string Currency,
    string Reason,
    Guid CounterpartyAccountId,
    string CounterpartyDescriptor,
    Guid InitiatedByUserId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

/// <summary>
/// TERS KAYIT. Event sourcing'de gecmis SILINMEZ: hatali bir islem, etkisini nötrleyen
/// yeni bir kayitla duzeltilir.
/// <para>
/// <see cref="OriginalTransactionId"/> duzeltilen islemi isaret eder; <see cref="Side"/>
/// bu hesapta ters kaydin yonudur ve orijinal hareketin TAM TERSIDIR. Bu sayede ekstre
/// hem hatali kaydi hem duzeltmesini gosterir — denetimin gormesi gereken de budur.
/// </para>
/// </summary>
public sealed record TransactionReversed(
    Guid AccountId,
    string AccountNumber,
    Guid BranchId,
    Guid TransactionId,
    string RequestId,
    Guid OriginalTransactionId,
    decimal Amount,
    string Currency,
    PostingSide Side,
    string Reason,
    Guid ApprovalRequestId,
    Guid ReversedByUserId,
    DateTimeOffset OccurredAtUtc) : IMovementEvent;

/// <summary>
/// Event govdesinde saklanan kayit yonu. Domain katmanindaki <c>PostingDirection</c> ile ayni
/// anlama gelir; ayri bir tip olmasinin nedeni event sozlesmesinin ic domain tipine
/// bagimli olmamasidir (event'ler kalicidir, domain tipleri degisebilir).
/// </summary>
public enum PostingSide
{
    Debit = 0,
    Credit = 1
}

public sealed record AccountFrozen(
    Guid AccountId,
    string AccountNumber,
    string Reason,
    Guid FrozenByUserId,
    string RequestedByModule,
    DateTimeOffset OccurredAtUtc) : IAccountEvent;

public sealed record AccountUnfrozen(
    Guid AccountId,
    string AccountNumber,
    string Reason,
    Guid UnfrozenByUserId,
    DateTimeOffset OccurredAtUtc) : IAccountEvent;

public sealed record AccountClosed(
    Guid AccountId,
    string AccountNumber,
    string Reason,
    Guid ClosedByUserId,
    DateTimeOffset OccurredAtUtc) : IAccountEvent;
