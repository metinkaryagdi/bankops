using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;

namespace BankOps.Shared.Contracts.BatchOps;

public enum EndOfDayStatus
{
    Running = 0,
    Completed = 1,
    CompletedWithWarnings = 2,
    Failed = 3
}

public sealed record EndOfDayCompletedIntegrationEvent(
    Guid RunId,
    DateOnly BusinessDate,
    EndOfDayStatus Status,
    int StepsExecuted,
    int StepsFailed,
    TimeSpan Duration,
    Guid TriggeredByUserId) : IntegrationEvent(BankOpsModules.BatchOps);

public sealed record ReconciliationCompletedIntegrationEvent(
    Guid RunId,
    DateOnly BusinessDate,
    bool IsBalanced,
    decimal TotalDebits,
    decimal TotalCredits,
    int MismatchCount) : IntegrationEvent(BankOpsModules.BatchOps);
