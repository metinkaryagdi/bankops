using BankOps.Modules.Loan.Domain;
using BankOps.Shared.Contracts.Loan;

namespace BankOps.Modules.Loan.Tests;

public sealed class LoanStateMachineTests
{
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid Manager = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);

    private static LoanApplication Draft(decimal amount = 120_000m, int termMonths = 36) =>
        LoanApplication.Create(
            "KRD-2026-00001", "Test Musteri", "12345678901", amount, "TRY", termMonths,
            annualInterestRatePercent: 42m, monthlyIncome: 90_000m, existingMonthlyDebt: 5_000m,
            purpose: "Ihtiyac", branchId: Branch, loanOfficerId: Officer, nowUtc: Now).Value;

    [Theory]
    [InlineData(LoanApplicationStatus.Draft, LoanApplicationStatus.UnderReview, true)]
    [InlineData(LoanApplicationStatus.Draft, LoanApplicationStatus.Approved, false)]
    [InlineData(LoanApplicationStatus.Draft, LoanApplicationStatus.Disbursed, false)]
    [InlineData(LoanApplicationStatus.UnderReview, LoanApplicationStatus.RiskScored, true)]
    [InlineData(LoanApplicationStatus.UnderReview, LoanApplicationStatus.PendingApproval, false)]
    [InlineData(LoanApplicationStatus.RiskScored, LoanApplicationStatus.PendingApproval, true)]
    [InlineData(LoanApplicationStatus.RiskScored, LoanApplicationStatus.Approved, true)]
    [InlineData(LoanApplicationStatus.PendingApproval, LoanApplicationStatus.Approved, true)]
    [InlineData(LoanApplicationStatus.PendingApproval, LoanApplicationStatus.Disbursed, false)]
    [InlineData(LoanApplicationStatus.Approved, LoanApplicationStatus.Disbursed, true)]
    [InlineData(LoanApplicationStatus.Rejected, LoanApplicationStatus.Approved, false)]
    [InlineData(LoanApplicationStatus.Disbursed, LoanApplicationStatus.Rejected, false)]
    public void Gecis_tablosu_beklendigi_gibi_calisir(
        LoanApplicationStatus from,
        LoanApplicationStatus to,
        bool allowed) =>
        LoanStateMachine.CanTransition(from, to).Should().Be(allowed);

    [Fact]
    public void Nihai_durumlardan_cikis_yoktur()
    {
        LoanStateMachine.NextStates(LoanApplicationStatus.Rejected).Should().BeEmpty();
        LoanStateMachine.NextStates(LoanApplicationStatus.Disbursed).Should().BeEmpty();
    }

    [Fact]
    public void Gecersiz_gecis_aciklayici_hata_doner()
    {
        var application = Draft();

        var result = application.Approve(Manager, "olur", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("loan.invalid_transition");
        result.Error.Message.Should().Contain("Draft").And.Contain("UnderReview");
    }

    [Fact]
    public void Mutlu_yol_bastan_sona_yurur()
    {
        var application = Draft();

        application.SubmitForReview(Now).IsSuccess.Should().BeTrue();
        application.Status.Should().Be(LoanApplicationStatus.UnderReview);

        var assessment = RiskAssessment.Create(78, "test", ["temiz profil"], 0.25m);
        application.ApplyRiskAssessment(assessment, "[]", Now).IsSuccess.Should().BeTrue();
        application.Status.Should().Be(LoanApplicationStatus.RiskScored);
        application.RiskGrade.Should().Be("B");

        var approvalId = Guid.NewGuid();
        application.SendToApproval(approvalId, Now).IsSuccess.Should().BeTrue();
        application.Status.Should().Be(LoanApplicationStatus.PendingApproval);
        application.ApprovalRequestId.Should().Be(approvalId);

        application.Approve(Manager, "uygundur", Now).IsSuccess.Should().BeTrue();
        application.Status.Should().Be(LoanApplicationStatus.Approved);

        var transactionId = Guid.NewGuid();
        var accountId = Guid.NewGuid();
        application.MarkDisbursed(accountId, transactionId, Officer, Now).IsSuccess.Should().BeTrue();

        application.Status.Should().Be(LoanApplicationStatus.Disbursed);
        application.LedgerTransactionId.Should().Be(transactionId);
        application.DisbursementAccountId.Should().Be(accountId);
    }

    [Fact]
    public void Red_gerekcesi_zorunludur()
    {
        var application = Draft();
        application.SubmitForReview(Now);

        var result = application.Reject(Manager, "  ", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("loan.rejection_reason_required");
    }

    [Fact]
    public void Onaylanmamis_kredi_kullandirilamaz()
    {
        var application = Draft();
        application.SubmitForReview(Now);

        var result = application.MarkDisbursed(Guid.NewGuid(), Guid.NewGuid(), Officer, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("loan.invalid_transition");
    }

    [Fact]
    public void Gecersiz_vade_ile_basvuru_olusturulamaz()
    {
        var tooShort = LoanApplication.Create(
            "K", "M", "1", 1_000m, "TRY", 2, 10m, 5_000m, 0m, "x", Branch, Officer, Now);

        var tooLong = LoanApplication.Create(
            "K", "M", "1", 1_000m, "TRY", 121, 10m, 5_000m, 0m, "x", Branch, Officer, Now);

        tooShort.IsFailure.Should().BeTrue();
        tooShort.Error.Code.Should().Be("loan.invalid_term");
        tooLong.IsFailure.Should().BeTrue();
    }

    [Fact]
    public void Anuite_taksiti_bilinen_degerle_uyusur()
    {
        // 100.000 TL, yillik %42 (aylik %3.5), 12 ay -> ~10.348 TL
        var installment = LoanApplication.CalculateInstallment(100_000m, 42m, 12);

        installment.Should().BeApproximately(10_348m, 5m);
        (installment * 12).Should().BeGreaterThan(100_000m, "faizli geri odeme anaparadan buyuktur.");
    }

    [Fact]
    public void Faizsiz_kredide_taksit_anaparanin_esit_bolunmesidir()
    {
        LoanApplication.CalculateInstallment(120_000m, 0m, 12).Should().Be(10_000m);
    }
}
