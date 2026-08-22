using BankOps.Modules.Approval.Domain;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;

namespace BankOps.Modules.Approval.Tests;

/// <summary>
/// GOREVLER AYRILIGI (segregation of duties) testleri.
/// Bu kural bir "guzel olurdu" degil, bankacilik ic kontrol sisteminin temelidir:
/// islemi baslatan kisi onu onaylayamaz.
/// </summary>
public sealed class MakerCheckerTests
{
    private static readonly Guid Maker = Guid.Parse("a1000000-0000-0000-0000-000000000001");
    private static readonly Guid Checker = Guid.Parse("a1000000-0000-0000-0000-000000000002");
    private static readonly Guid Branch = Guid.Parse("b1000000-0000-0000-0000-000000000001");
    private static readonly Guid OtherBranch = Guid.Parse("b1000000-0000-0000-0000-000000000002");
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);

    private static ApprovalRequest Pending(
        Guid? makerUserId = null,
        Guid? branchId = null,
        string requiredRole = BankOpsRoles.BranchManager) =>
        ApprovalRequest.Create(
            id: Guid.NewGuid(),
            ApprovalRequestTypes.HighValueTransfer,
            referenceId: Guid.NewGuid(),
            summary: "75.000 TRY transfer",
            payloadJson: """{"amount":75000}""",
            makerUserId: makerUserId ?? Maker,
            makerRole: BankOpsRoles.Teller,
            branchId: branchId ?? Branch,
            amount: 75_000m,
            currency: "TRY",
            requiredRole: requiredRole,
            matchedRuleCode: "TRANSFER_GT_50K",
            idempotencyKey: null,
            createdAtUtc: Now);

    [Fact]
    public void Maker_kendi_talebini_onaylayamaz()
    {
        var request = Pending();

        var result = request.Approve(Maker, BankOpsRoles.BranchManager, Branch, "kendim onayliyorum", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.segregation_of_duties");
        request.Status.Should().Be(ApprovalStatus.Pending, "reddedilen karar durumu degistirmemelidir.");
    }

    [Fact]
    public void Maker_kendi_talebini_reddedemez_de()
    {
        var request = Pending();

        var result = request.Reject(Maker, BankOpsRoles.BranchManager, Branch, "vazgectim", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.segregation_of_duties");
    }

    [Fact]
    public void Farkli_bir_kullanici_dogru_rolle_onaylayabilir()
    {
        var request = Pending();

        var result = request.Approve(Checker, BankOpsRoles.BranchManager, Branch, "uygundur", Now);

        result.IsSuccess.Should().BeTrue();
        request.Status.Should().Be(ApprovalStatus.Approved);
        request.CheckerUserId.Should().Be(Checker);
        request.DecidedAtUtc.Should().Be(Now);
    }

    [Fact]
    public void Yetersiz_rol_karar_veremez()
    {
        var request = Pending(requiredRole: BankOpsRoles.BranchManager);

        var result = request.Approve(Checker, BankOpsRoles.Teller, Branch, null, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.insufficient_role");
        result.Error.Message.Should().Contain(BankOpsRoles.BranchManager);
    }

    [Fact]
    public void Admin_her_talebi_karara_baglayabilir()
    {
        var request = Pending(requiredRole: BankOpsRoles.ComplianceOfficer);

        var result = request.Approve(Checker, BankOpsRoles.Admin, checkerBranchId: null, "yonetici karari", Now);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Baska_subenin_muduru_karar_veremez()
    {
        var request = Pending(branchId: Branch);

        var result = request.Approve(Checker, BankOpsRoles.BranchManager, OtherBranch, null, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.branch_mismatch");
    }

    [Fact]
    public void Sube_bagimsiz_talepler_sube_kontrolune_takilmaz()
    {
        var request = ApprovalRequest.Create(
            Guid.NewGuid(),
            ApprovalRequestTypes.ComplianceCaseRelease, Guid.NewGuid(), "Kayit kapatma", "{}",
            Maker, BankOpsRoles.ComplianceOfficer, branchId: null, amount: null, currency: "TRY",
            requiredRole: BankOpsRoles.ComplianceOfficer, matchedRuleCode: "COMPLIANCE_RELEASE",
            idempotencyKey: null, createdAtUtc: Now);

        var result = request.Approve(Checker, BankOpsRoles.ComplianceOfficer, OtherBranch, "incelendi", Now);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Sonuclanmis_talep_tekrar_karara_baglanamaz()
    {
        var request = Pending();
        request.Approve(Checker, BankOpsRoles.BranchManager, Branch, "ok", Now);

        var second = request.Approve(Checker, BankOpsRoles.BranchManager, Branch, "tekrar", Now);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("approval.already_decided");
    }

    [Fact]
    public void Red_kararinda_gerekce_zorunludur()
    {
        var request = Pending();

        var result = request.Reject(Checker, BankOpsRoles.BranchManager, Branch, "   ", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.rejection_reason_required");
        request.Status.Should().Be(ApprovalStatus.Pending);
    }

    [Fact]
    public void Onay_kararinda_yorum_zorunlu_degildir()
    {
        var request = Pending();

        var result = request.Approve(Checker, BankOpsRoles.BranchManager, Branch, comment: null, Now);

        result.IsSuccess.Should().BeTrue();
    }

    [Fact]
    public void Geri_cekilen_talep_karara_baglanamaz()
    {
        var request = Pending();
        request.Withdraw(Maker, "Yanlis hesap sectim", Now).IsSuccess.Should().BeTrue();

        var result = request.Approve(Checker, BankOpsRoles.BranchManager, Branch, null, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.already_decided");
        request.Status.Should().Be(ApprovalStatus.Cancelled);
    }

    [Fact]
    public void Talebi_yalnizca_onu_olusturan_kullanici_geri_cekebilir()
    {
        var request = Pending();

        var result = request.Withdraw(Checker, "ben dusureyim", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.withdraw_not_maker");
        request.Status.Should().Be(ApprovalStatus.Pending,
            "baskasinin talebini dusurmek gorevler ayriligini dolanmanin sessiz bir yolu olurdu.");
    }

    [Fact]
    public void Geri_cekmede_gerekce_zorunludur()
    {
        var request = Pending();

        var result = request.Withdraw(Maker, "   ", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.withdraw_reason_required");
        request.Status.Should().Be(ApprovalStatus.Pending);
    }

    [Fact]
    public void Karara_baglanmis_talep_geri_cekilemez()
    {
        var request = Pending();
        request.Approve(Checker, BankOpsRoles.BranchManager, Branch, "uygundur", Now);

        var result = request.Withdraw(Maker, "vazgectim", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("approval.already_decided");
        request.Status.Should().Be(ApprovalStatus.Approved);
    }

    [Fact]
    public void Olusturulan_talep_domain_event_yayinlar()
    {
        var request = Pending();

        request.DomainEvents.Should().ContainSingle()
            .Which.Should().BeOfType<Domain.Events.ApprovalRequestCreatedDomainEvent>();
    }

    [Fact]
    public void Onay_karari_payload_i_degistirmeden_event_e_tasir()
    {
        var request = Pending();
        request.ClearDomainEvents();

        request.Approve(Checker, BankOpsRoles.BranchManager, Branch, "uygundur", Now);

        var @event = request.DomainEvents.OfType<Domain.Events.ApprovalRequestApprovedDomainEvent>().Single();

        @event.PayloadJson.Should().Be("""{"amount":75000}""",
            "motor payload'i yorumlamaz, oldugu gibi consumer'a geri verir.");
        @event.CheckerUserId.Should().Be(Checker);
        @event.MakerUserId.Should().Be(Maker);
    }
}
