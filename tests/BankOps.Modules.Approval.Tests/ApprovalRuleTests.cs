using BankOps.Modules.Approval.Domain;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;

namespace BankOps.Modules.Approval.Tests;

/// <summary>Konfigure edilebilir esik kurallarinin eslesme mantigi.</summary>
public sealed class ApprovalRuleTests
{
    private static ApprovalRule Rule(
        decimal minAmount = 50_000m,
        string requestType = ApprovalRequestTypes.HighValueTransfer,
        string currency = "TRY",
        string requiredRole = BankOpsRoles.BranchManager,
        int priority = 10) =>
        ApprovalRule.Seed(
            Guid.NewGuid(), "TEST_RULE", requestType, minAmount, currency, requiredRole, priority, "test");

    [Theory]
    [InlineData(49_999.99, false)]
    [InlineData(50_000, true)]
    [InlineData(50_000.01, true)]
    [InlineData(1_000_000, true)]
    public void Esik_dahil_olmak_uzere_ustundeki_tutarlar_kurala_takilir(decimal amount, bool expected)
    {
        var rule = Rule(minAmount: 50_000m);

        rule.Matches(ApprovalRequestTypes.HighValueTransfer, amount, "TRY").Should().Be(expected);
    }

    [Fact]
    public void Farkli_islem_tipi_kurala_takilmaz()
    {
        var rule = Rule(requestType: ApprovalRequestTypes.HighValueTransfer);

        rule.Matches(ApprovalRequestTypes.LoanApplication, 1_000_000m, "TRY").Should().BeFalse();
    }

    [Fact]
    public void Farkli_para_birimi_kurala_takilmaz()
    {
        var rule = Rule(currency: "TRY");

        rule.Matches(ApprovalRequestTypes.HighValueTransfer, 1_000_000m, "USD").Should().BeFalse(
            "TRY için tanımlı 50.000 eşiği USD için anlamsızdır; FX çevrimi v1 kapsam dışı.");
    }

    [Fact]
    public void Pasif_kural_eslesmez()
    {
        var rule = Rule();
        rule.Update(50_000m, BankOpsRoles.BranchManager, 10, "kapatıldı", isActive: false);

        rule.Matches(ApprovalRequestTypes.HighValueTransfer, 100_000m, "TRY").Should().BeFalse();
    }

    [Fact]
    public void Tutarsiz_talepler_yalnizca_sifir_esikli_kurallara_duser()
    {
        var zeroThreshold = Rule(minAmount: 0m, requestType: ApprovalRequestTypes.AccountClosure);
        var positiveThreshold = Rule(minAmount: 1m, requestType: ApprovalRequestTypes.AccountClosure);

        zeroThreshold.Matches(ApprovalRequestTypes.AccountClosure, null, "TRY").Should().BeTrue();
        positiveThreshold.Matches(ApprovalRequestTypes.AccountClosure, null, "TRY").Should().BeFalse();
    }

    [Fact]
    public void Gecersiz_rol_ile_kural_olusturulamaz()
    {
        var result = ApprovalRule.Create(
            "BAD", ApprovalRequestTypes.HighValueTransfer, 1m, "TRY", "Superuser", 1, "x");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.rule.invalid_role");
    }

    [Fact]
    public void Negatif_esik_kabul_edilmez()
    {
        var result = ApprovalRule.Create(
            "BAD", ApprovalRequestTypes.HighValueTransfer, -1m, "TRY", BankOpsRoles.BranchManager, 1, "x");

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.rule.negative_threshold");
    }

    [Fact]
    public void Yuksek_oncelikli_kural_eslesmede_once_gelir()
    {
        // Gercek konfigurasyon: 50K uzeri sube muduru, 500K uzeri uyum birimi.
        var branchManagerRule = Rule(minAmount: 50_000m, requiredRole: BankOpsRoles.BranchManager, priority: 10);
        var complianceRule = Rule(minAmount: 500_000m, requiredRole: BankOpsRoles.ComplianceOfficer, priority: 20);

        var rules = new[] { branchManagerRule, complianceRule }
            .OrderByDescending(r => r.Priority)
            .ThenByDescending(r => r.MinAmount)
            .ToList();

        var matchFor600K = rules.First(r => r.Matches(ApprovalRequestTypes.HighValueTransfer, 600_000m, "TRY"));
        var matchFor60K = rules.First(r => r.Matches(ApprovalRequestTypes.HighValueTransfer, 60_000m, "TRY"));

        matchFor600K.RequiredRole.Should().Be(BankOpsRoles.ComplianceOfficer);
        matchFor60K.RequiredRole.Should().Be(BankOpsRoles.BranchManager);
    }
}
