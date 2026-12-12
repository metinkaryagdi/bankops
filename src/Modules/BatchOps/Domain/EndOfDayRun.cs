using BankOps.Shared.Contracts.BatchOps;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.BatchOps.Domain;

/// <summary>
/// Bir gun sonu (EOD) calismasi. Adimlarin sonucu tek tek kaydedilir ki
/// "gun sonu neden yarim kaldi" sorusu ertesi sabah cevaplanabilsin.
/// </summary>
public sealed class EndOfDayRun : AggregateRoot<Guid>
{
    private readonly List<EndOfDayStep> _steps = [];

    private EndOfDayRun() { }

    private EndOfDayRun(Guid id, DateOnly businessDate, Guid triggeredByUserId, bool isManual, DateTimeOffset startedAtUtc)
        : base(id)
    {
        BusinessDate = businessDate;
        TriggeredByUserId = triggeredByUserId;
        IsManual = isManual;
        StartedAtUtc = startedAtUtc;
        Status = EndOfDayStatus.Running;
    }

    public DateOnly BusinessDate { get; private set; }

    public EndOfDayStatus Status { get; private set; }

    public Guid TriggeredByUserId { get; private set; }

    /// <summary>Demo icin elle tetiklendi mi, yoksa Quartz zamanlayicisi mi calistirdi?</summary>
    public bool IsManual { get; private set; }

    public DateTimeOffset StartedAtUtc { get; private set; }

    public DateTimeOffset? CompletedAtUtc { get; private set; }

    public IReadOnlyCollection<EndOfDayStep> Steps => _steps.AsReadOnly();

    public TimeSpan Duration => (CompletedAtUtc ?? StartedAtUtc) - StartedAtUtc;

    public static EndOfDayRun Start(DateOnly businessDate, Guid triggeredByUserId, bool isManual, DateTimeOffset nowUtc) =>
        new(Guid.NewGuid(), businessDate, triggeredByUserId, isManual, nowUtc);

    public EndOfDayStep RecordStep(string name, bool succeeded, string outcome, TimeSpan duration, DateTimeOffset nowUtc)
    {
        var step = new EndOfDayStep(Guid.NewGuid(), Id, _steps.Count + 1, name, succeeded, outcome, duration, nowUtc);
        _steps.Add(step);
        return step;
    }

    public Result Complete(DateTimeOffset nowUtc)
    {
        if (Status != EndOfDayStatus.Running)
            return Result.Failure(Error.Conflict("batch.eod.already_completed", "Bu çalışma zaten sonuçlanmış."));

        var failed = _steps.Count(s => !s.Succeeded);

        Status = failed switch
        {
            0 => EndOfDayStatus.Completed,
            _ when failed == _steps.Count => EndOfDayStatus.Failed,
            _ => EndOfDayStatus.CompletedWithWarnings
        };

        CompletedAtUtc = nowUtc;
        return Result.Success();
    }

    public void MarkFailed(DateTimeOffset nowUtc)
    {
        Status = EndOfDayStatus.Failed;
        CompletedAtUtc = nowUtc;
    }
}

public sealed class EndOfDayStep : Entity<Guid>
{
    private EndOfDayStep() { }

    internal EndOfDayStep(
        Guid id,
        Guid runId,
        int sequence,
        string name,
        bool succeeded,
        string outcome,
        TimeSpan duration,
        DateTimeOffset completedAtUtc) : base(id)
    {
        RunId = runId;
        Sequence = sequence;
        Name = name;
        Succeeded = succeeded;
        Outcome = outcome;
        DurationMs = (long)duration.TotalMilliseconds;
        CompletedAtUtc = completedAtUtc;
    }

    public Guid RunId { get; private set; }

    public int Sequence { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public bool Succeeded { get; private set; }

    public string Outcome { get; private set; } = string.Empty;

    public long DurationMs { get; private set; }

    public DateTimeOffset CompletedAtUtc { get; private set; }
}
