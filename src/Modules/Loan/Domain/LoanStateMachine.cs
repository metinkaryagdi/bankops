using BankOps.Shared.Contracts.Loan;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Loan.Domain;

/// <summary>
/// Kredi basvurusunun izin verilen durum gecisleri — TEK YERDE, veri olarak.
/// <para>
/// Gecisleri if/else zincirlerine dagitmak yerine acik bir tablo tutmanin sebebi:
/// yeni bir durum eklendiginde nelerin degisecegi tek bakista gorulur ve
/// "bu gecis mumkun mu" sorusu test edilebilir bir fonksiyona doner.
/// </para>
/// </summary>
public static class LoanStateMachine
{
    private static readonly Dictionary<LoanApplicationStatus, LoanApplicationStatus[]> Allowed = new()
    {
        [LoanApplicationStatus.Draft] = [LoanApplicationStatus.UnderReview, LoanApplicationStatus.Rejected],
        [LoanApplicationStatus.UnderReview] = [LoanApplicationStatus.RiskScored, LoanApplicationStatus.Rejected],
        [LoanApplicationStatus.RiskScored] =
        [
            LoanApplicationStatus.PendingApproval,
            LoanApplicationStatus.Approved,
            LoanApplicationStatus.Rejected
        ],
        [LoanApplicationStatus.PendingApproval] = [LoanApplicationStatus.Approved, LoanApplicationStatus.Rejected],
        [LoanApplicationStatus.Approved] = [LoanApplicationStatus.Disbursed],
        [LoanApplicationStatus.Rejected] = [],
        [LoanApplicationStatus.Disbursed] = []
    };

    public static bool CanTransition(LoanApplicationStatus from, LoanApplicationStatus to) =>
        Allowed.TryGetValue(from, out var targets) && targets.Contains(to);

    public static IReadOnlyList<LoanApplicationStatus> NextStates(LoanApplicationStatus from) =>
        Allowed.TryGetValue(from, out var targets) ? targets : [];

    public static Result EnsureTransition(LoanApplicationStatus from, LoanApplicationStatus to)
    {
        if (CanTransition(from, to)) return Result.Success();

        var allowed = NextStates(from);
        var allowedText = allowed.Count == 0 ? "yok (nihai durum)" : string.Join(", ", allowed);

        return Result.Failure(Error.Conflict(
            "loan.invalid_transition",
            $"'{from}' durumundan '{to}' durumuna geçilemez. İzin verilen geçişler: {allowedText}."));
    }
}
