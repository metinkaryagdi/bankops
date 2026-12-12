using BankOps.Modules.Identity.Domain;
using BankOps.Modules.Identity.Domain.Events;
using BankOps.Shared.Kernel.Abstractions;

namespace BankOps.Modules.Identity.Tests;

/// <summary>
/// Rol ve sube kurallari. Sube bazli yetkilendirme ve maker-checker rotasyonu
/// "her kullanicinin bir subesi var" varsayimina dayanir; Admin bilincli istisnadir.
/// </summary>
public sealed class UserRoleAndBranchTests
{
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid OtherBranch = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);

    private static User Teller() => User.Create(
        "gise.test", "gise@bankops.local", "Gişe Test", "hash",
        BankOpsRoles.Teller, Branch, Now).Value;

    [Theory]
    [InlineData(BankOpsRoles.Teller)]
    [InlineData(BankOpsRoles.LoanOfficer)]
    [InlineData(BankOpsRoles.BranchManager)]
    [InlineData(BankOpsRoles.ComplianceOfficer)]
    [InlineData(BankOpsRoles.BackOffice)]
    public void Admin_disindaki_roller_icin_sube_zorunludur(string role)
    {
        var result = User.Create("kullanıcı", "k@bankops.local", "Kullanıcı", "hash", role, branchId: null, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.branch_required");
    }

    [Fact]
    public void Admin_sube_bagimsiz_olusturulabilir()
    {
        var result = User.Create(
            "admin2", "admin2@bankops.local", "Admin İki", "hash", BankOpsRoles.Admin, branchId: null, Now);

        result.IsSuccess.Should().BeTrue();
        result.Value.BranchId.Should().BeNull();
    }

    [Fact]
    public void System_rolu_kullaniciya_atanamaz()
    {
        // System yalnizca batch/outbox baglaminin kimligidir; bir insana atanmasi,
        // hicbir politikanin kapsamadigi bir "sinirsiz" hesap uretirdi.
        BankOpsRoles.IsAssignable(BankOpsRoles.System).Should().BeFalse();

        var result = User.Create(
            "sistem", "sistem@bankops.local", "Sistem", "hash", BankOpsRoles.System, Branch, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.invalid_role");
    }

    [Fact]
    public void System_rolune_gecis_de_reddedilir()
    {
        var user = Teller();

        var result = user.ChangeRole(BankOpsRoles.System, Branch);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.invalid_role");
        user.Role.Should().Be(BankOpsRoles.Teller, "başarısız değişiklik durumu bozmamalıdır");
    }

    [Fact]
    public void Bilinmeyen_rol_reddedilir()
    {
        var result = User.Create("kullanıcı", "k@bankops.local", "Kullanıcı", "hash", "SuperAdmin", Branch, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.invalid_role");
    }

    [Fact]
    public void Rol_degisimi_subeyi_de_tasir_ve_olay_uretir()
    {
        var user = Teller();
        user.ClearDomainEvents();

        var result = user.ChangeRole(BankOpsRoles.BranchManager, OtherBranch);

        result.IsSuccess.Should().BeTrue();
        user.Role.Should().Be(BankOpsRoles.BranchManager);
        user.BranchId.Should().Be(OtherBranch);

        var raised = user.DomainEvents.OfType<UserRoleChangedDomainEvent>().Should().ContainSingle().Subject;
        raised.PreviousRole.Should().Be(BankOpsRoles.Teller);
        raised.NewRole.Should().Be(BankOpsRoles.BranchManager);
        raised.BranchId.Should().Be(OtherBranch);
    }

    [Fact]
    public void Rol_degisiminde_de_sube_zorunlulugu_korunur()
    {
        var user = Teller();

        var result = user.ChangeRole(BankOpsRoles.BranchManager, newBranchId: null);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.branch_required");
        user.BranchId.Should().Be(Branch);
    }

    [Fact]
    public void Admin_e_yukseltilen_kullanici_subesini_birakabilir()
    {
        var user = Teller();

        var result = user.ChangeRole(BankOpsRoles.Admin, newBranchId: null);

        result.IsSuccess.Should().BeTrue();
        user.BranchId.Should().BeNull();
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    public void Cok_kisa_kullanici_adi_reddedilir(string userName)
    {
        var result = User.Create(userName, "k@bankops.local", "Kullanıcı", "hash", BankOpsRoles.Teller, Branch, Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.invalid_username");
    }

    [Fact]
    public void Kullanici_adi_ve_eposta_normallestirilir()
    {
        var result = User.Create(
            "  GISE.Kadikoy ", " GISE@BankOps.Local ", "  Ayşe Yılmaz ", "hash", BankOpsRoles.Teller, Branch, Now);

        result.IsSuccess.Should().BeTrue();
        result.Value.UserName.Should().Be("gise.kadikoy");
        result.Value.Email.Should().Be("gise@bankops.local");
        result.Value.FullName.Should().Be("Ayşe Yılmaz");
    }

    [Fact]
    public void Pasiflestirme_tekrarlandiginda_ikinci_olay_uretilmez()
    {
        var user = Teller();
        user.ClearDomainEvents();

        user.Deactivate();
        user.Deactivate();

        user.IsActive.Should().BeFalse();
        user.DomainEvents.OfType<UserDeactivatedDomainEvent>().Should().ContainSingle();
    }
}
