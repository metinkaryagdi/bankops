using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Shared.Contracts.Ledger;

public enum MovementDirection
{
    Debit = 0,
    Credit = 1
}

public enum MovementType
{
    Deposit = 0,
    Withdrawal = 1,
    TransferOut = 2,
    TransferIn = 3,
    InterestAccrual = 4,
    LoanDisbursement = 5,
    Reversal = 6
}

public sealed record AccountOpenedIntegrationEvent(
    Guid AccountId,
    string AccountNumber,
    string OwnerName,
    AccountKind Kind,
    string Currency,
    Guid BranchId,
    Guid OpenedByUserId) : IntegrationEvent(BankOpsModules.Ledger);

/// <summary>
/// Bir hesapta para hareketi olustu. Compliance bu event'i AML kurallarindan gecirir,
/// Audit kalici log'a yazar, Notification gerekirse uyari uretir.
/// Her transfer IKI event uretir (kaynakta Debit, hedefte Credit) — ayni TransactionId ile.
/// </summary>
public sealed record MoneyMovementRecordedIntegrationEvent(
    Guid AccountId,
    string AccountNumber,
    Guid TransactionId,
    MovementDirection Direction,
    MovementType MovementType,
    decimal Amount,
    string Currency,
    decimal BalanceAfter,
    Guid? CounterpartyAccountId,
    string? CounterpartyDescriptor,
    Guid BranchId,
    Guid InitiatedByUserId,
    DateTimeOffset ValueDateUtc) : IntegrationEvent(BankOpsModules.Ledger);

public sealed record AccountFrozenIntegrationEvent(
    Guid AccountId,
    string AccountNumber,
    string Reason,
    Guid FrozenByUserId,
    string RequestedByModule) : IntegrationEvent(BankOpsModules.Ledger);

public sealed record AccountUnfrozenIntegrationEvent(
    Guid AccountId,
    string AccountNumber,
    string Reason,
    Guid UnfrozenByUserId) : IntegrationEvent(BankOpsModules.Ledger);

public sealed record AccountClosedIntegrationEvent(
    Guid AccountId,
    string AccountNumber,
    string Reason,
    Guid ClosedByUserId) : IntegrationEvent(BankOpsModules.Ledger);

/// <summary>Esik ustu transfer onaya dustu; fon bloke edildi ama defter bakiyesi degismedi.</summary>
public sealed record TransferHeldForApprovalIntegrationEvent(
    Guid AccountId,
    Guid TransactionId,
    Guid ApprovalRequestId,
    decimal Amount,
    string Currency,
    Guid ToAccountId,
    Guid InitiatedByUserId) : IntegrationEvent(BankOpsModules.Ledger);
