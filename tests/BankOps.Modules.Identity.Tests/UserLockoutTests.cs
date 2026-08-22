using BankOps.Modules.Identity.Domain;
using BankOps.Modules.Identity.Domain.Events;
using BankOps.Shared.Kernel.Abstractions;

namespace BankOps.Modules.Identity.Tests;

/// <summary>
/// Kaba kuvvet korumasi. Kilit karari aggregate'in icindedir: hangi yoldan
/// (HTTP, batch, seed) gelinirse gelinsin ayni sekilde uygular.
/// </summary>
public sealed class UserLockoutTests
{
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);

    private static User Teller() => User.Create(
        "gise.test", "gise@bankops.local", "Gise Test", "hash",
        BankOpsRoles.Teller, Branch, Now).Value;

    [Fact]
    public void Esik_altinda_kalan_denemeler_kilitlemez()
    {
        var user = Teller();

        for (var i = 0; i < User.MaxFailedLoginAttempts - 1; i++)
        {
            user.RecordFailedLogin(Now);
        }

        user.IsLockedOut(Now).Should().BeFalse();
        user.FailedLoginCount.Should().Be(User.MaxFailedLoginAttempts - 1);
        user.LockedUntilUtc.Should().BeNull();
    }

    [Fact]
    public void Besinci_basarisiz_denemede_hesap_kilitlenir()
    {
        var user = Teller();

        for (var i = 0; i < User.MaxFailedLoginAttempts; i++)
        {
            user.RecordFailedLogin(Now);
        }

        user.IsLockedOut(Now).Should().BeTrue();
        user.LockedUntilUtc.Should().Be(Now.Add(User.LockoutDuration));

        // Sayac sifirlanir: kilit acildiktan sonra kullanici yeniden 5 hakla baslar,
        // aksi halde tek bir hata kullaniciyi kalici olarak kilitli tutardi.
        user.FailedLoginCount.Should().Be(0);

        user.DomainEvents.OfType<UserLockedOutDomainEvent>().Should().ContainSingle()
            .Which.LockedUntilUtc.Should().Be(Now.Add(User.LockoutDuration));
    }

    [Fact]
    public void Kilitliyken_giris_reddedilir()
    {
        var user = Teller();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++) user.RecordFailedLogin(Now);

        var result = user.RecordSuccessfulLogin(Now.AddMinutes(1));

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.locked_out");
        user.LastLoginAtUtc.Should().BeNull();
    }

    [Fact]
    public void Kilit_suresi_dolunca_giris_yeniden_mumkun_olur()
    {
        var user = Teller();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++) user.RecordFailedLogin(Now);

        var afterLockout = Now.Add(User.LockoutDuration).AddSeconds(1);

        user.IsLockedOut(afterLockout).Should().BeFalse();

        var result = user.RecordSuccessfulLogin(afterLockout);

        result.IsSuccess.Should().BeTrue();
        user.LockedUntilUtc.Should().BeNull("basarili giris kilit izini temizler");
        user.LastLoginAtUtc.Should().Be(afterLockout);
    }

    [Fact]
    public void Kilit_suresinin_tam_dolum_ani_henuz_serbest_degildir()
    {
        var user = Teller();
        for (var i = 0; i < User.MaxFailedLoginAttempts; i++) user.RecordFailedLogin(Now);

        var expiry = Now.Add(User.LockoutDuration);

        user.IsLockedOut(expiry.AddSeconds(-1)).Should().BeTrue();
        user.IsLockedOut(expiry).Should().BeFalse("kilit '... saatine kadar' gecerlidir");
    }

    [Fact]
    public void Basarili_giris_birikmis_hatali_deneme_sayacini_sifirlar()
    {
        var user = Teller();
        user.RecordFailedLogin(Now);
        user.RecordFailedLogin(Now);

        user.RecordSuccessfulLogin(Now.AddMinutes(1)).IsSuccess.Should().BeTrue();

        user.FailedLoginCount.Should().Be(0);
        user.DomainEvents.OfType<UserLoggedInDomainEvent>().Should().ContainSingle();
    }

    [Fact]
    public void Pasif_kullanici_kilit_olmasa_bile_giris_yapamaz()
    {
        var user = Teller();
        user.Deactivate();

        var result = user.RecordSuccessfulLogin(Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("identity.user.inactive");
    }
}
