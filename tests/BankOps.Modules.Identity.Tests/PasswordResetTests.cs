using BankOps.Modules.Identity.Domain;
using BankOps.Modules.Identity.Domain.Events;
using BankOps.Shared.Kernel.Abstractions;

namespace BankOps.Modules.Identity.Tests;

/// <summary>
/// Admin tarafindan sifre sifirlama: gecici sifre + ilk giriste zorunlu degisim.
/// Bkz. README "Admin tarafindan sifre sifirlama".
/// </summary>
public sealed class PasswordResetTests
{
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);

    private static User Teller() => User.Create(
        "gise.test", "gise@bankops.local", "Gise Test", "original-hash",
        BankOpsRoles.Teller, Branch, Now).Value;

    [Fact]
    public void Yeni_kullanici_zorunlu_degisim_isaretiyle_baslamaz()
    {
        Teller().MustChangePassword.Should().BeFalse();
    }

    [Fact]
    public void Admin_sifirlamasi_gecici_hash_i_uygular_ve_zorunlu_degisimi_isaretler()
    {
        var user = Teller();
        user.ClearDomainEvents();

        user.ResetPasswordByAdmin("temporary-hash");

        user.PasswordHash.Should().Be("temporary-hash");
        user.MustChangePassword.Should().BeTrue();
    }

    [Fact]
    public void Admin_sifirlamasi_Identity_PasswordReset_olayini_uretir()
    {
        var user = Teller();
        user.ClearDomainEvents();

        user.ResetPasswordByAdmin("temporary-hash");

        var raised = user.DomainEvents.OfType<PasswordResetDomainEvent>().Should().ContainSingle().Subject;
        raised.UserId.Should().Be(user.Id);
        raised.UserName.Should().Be(user.UserName);
    }

    [Fact]
    public void Kullanicinin_kendi_sifre_degisimi_zorunlu_isareti_dusurur()
    {
        var user = Teller();
        user.ResetPasswordByAdmin("temporary-hash");
        user.MustChangePassword.Should().BeTrue("on kosul: sifirlama isareti kaldirmis olmali");

        user.SetPasswordHash("user-chosen-hash");

        user.MustChangePassword.Should().BeFalse(
            "gecici sifreyi kendi secimiyle degistiren kullanici artik zorunlu degisim akisinda degildir");
        user.PasswordHash.Should().Be("user-chosen-hash");
    }
}
