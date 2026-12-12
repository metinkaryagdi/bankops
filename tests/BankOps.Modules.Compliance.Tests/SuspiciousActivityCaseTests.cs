using BankOps.Modules.Compliance.Domain;
using BankOps.Modules.Compliance.Domain.Events;
using BankOps.Shared.Contracts.Compliance;

namespace BankOps.Modules.Compliance.Tests;

/// <summary>
/// Suphe kaydinin durum makinesi. Kritik ayrim: SERBEST BIRAKMA (riski azaltan yon)
/// maker-checker onayina tabidir, YUKSELTME (riski buyuten yon) tek kisinin yetkisindedir.
/// </summary>
public sealed class SuspiciousActivityCaseTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid Officer = Guid.NewGuid();
    private static readonly Guid SeniorOfficer = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static SuspiciousActivityCase Open() => SuspiciousActivityCase.Open(
        "SAR-20260315-0001", Account, "TR000000000001", Guid.NewGuid(),
        "AML.ROUND_AMOUNT", "Yuvarlak tutar deseni", RiskSeverity.Low,
        "100.000,00 TRY tutarı 10.000 katlarına uyuyor.", 100_000m, "TRY", Branch, Now);

    [Fact]
    public void Yeni_kayit_acik_baslar_ve_olay_uretir()
    {
        var @case = Open();

        @case.Status.Should().Be(ComplianceCaseStatus.Open);
        @case.IsOpen.Should().BeTrue();
        @case.DecidedByUserId.Should().BeNull();
        @case.DomainEvents.OfType<SuspiciousActivityDetectedDomainEvent>().Should().ContainSingle();
    }

    [Fact]
    public void Incelemeye_alma_yalnizca_acik_kayitta_mumkundur()
    {
        var @case = Open();

        @case.AssignToReviewer(Officer, Now).IsSuccess.Should().BeTrue();
        @case.Status.Should().Be(ComplianceCaseStatus.UnderReview);
        @case.AssignedToUserId.Should().Be(Officer);

        var second = @case.AssignToReviewer(SeniorOfficer, Now);
        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("compliance.case.not_open");
        @case.AssignedToUserId.Should().Be(Officer);
    }

    [Fact]
    public void Serbest_birakma_talebi_kaydi_onay_bekler_duruma_alir()
    {
        var @case = Open();
        var approvalRequestId = Guid.NewGuid();

        var result = @case.RequestRelease(approvalRequestId, "Müşteri belgeleri ibraz etti.", Now);

        result.IsSuccess.Should().BeTrue();
        @case.Status.Should().Be(ComplianceCaseStatus.PendingRelease);
        @case.ReleaseApprovalRequestId.Should().Be(approvalRequestId);

        // Karar gelene kadar kayit ACIK sayilir: hesabin kisiti kalkmis olmaz.
        @case.IsOpen.Should().BeTrue();
    }

    [Fact]
    public void Serbest_birakma_talebi_inceleme_notu_ister()
    {
        var @case = Open();

        var result = @case.RequestRelease(Guid.NewGuid(), "  ", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("compliance.case.notes_required");
        @case.Status.Should().Be(ComplianceCaseStatus.Open);
    }

    [Fact]
    public void Onay_bekleyen_kayit_icin_ikinci_serbest_birakma_talebi_acilamaz()
    {
        var @case = Open();
        @case.RequestRelease(Guid.NewGuid(), "ilk talep", Now);

        var second = @case.RequestRelease(Guid.NewGuid(), "ikinci talep", Now);

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("compliance.case.not_reviewable");
    }

    [Fact]
    public void Onay_reddedilirse_kayit_incelemeye_geri_doner()
    {
        var @case = Open();
        @case.RequestRelease(Guid.NewGuid(), "belgeler ibraz edildi", Now);

        @case.ReturnToReview("Belgeler yetersiz.", Now).IsSuccess.Should().BeTrue();

        @case.Status.Should().Be(ComplianceCaseStatus.UnderReview);
        @case.ReleaseApprovalRequestId.Should().BeNull("düşen onay talebi kayıtta asılı kalmamalıdır");
        @case.ReviewNotes.Should().Contain("Belgeler yetersiz.");
    }

    [Fact]
    public void Yukseltme_gerekce_ister()
    {
        var @case = Open();

        var result = @case.Escalate(Officer, "   ", Now);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be("compliance.case.notes_required");
        @case.Status.Should().Be(ComplianceCaseStatus.Open);
    }

    [Fact]
    public void Yukseltme_tek_uyum_uzmaninin_kararidir()
    {
        var @case = Open();

        var result = @case.Escalate(Officer, "Müşteri açıklama yapmadı.", Now);

        result.IsSuccess.Should().BeTrue();
        @case.Status.Should().Be(ComplianceCaseStatus.Escalated);
        @case.IsOpen.Should().BeFalse();
        @case.DomainEvents.OfType<ComplianceCaseDecidedDomainEvent>().Should().ContainSingle()
            .Which.Status.Should().Be(ComplianceCaseStatus.Escalated);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Sonuclanmis_kayit_yeniden_karara_baglanamaz(bool escalate)
    {
        var @case = Open();

        if (escalate) @case.Escalate(Officer, "gerekçe", Now);
        else @case.Clear(Officer, "temiz", Now);

        @case.Clear(SeniorOfficer, "fikrimi değiştirdim", Now).Error.Code
            .Should().Be("compliance.case.already_closed");
        @case.Escalate(SeniorOfficer, "fikrimi değiştirdim", Now).Error.Code
            .Should().Be("compliance.case.already_closed");
    }

    [Fact]
    public void Kapatma_karari_uyum_kaydini_temizler_ve_olay_uretir()
    {
        var @case = Open();
        @case.RequestRelease(Guid.NewGuid(), "belgeler tamam", Now);
        @case.ClearDomainEvents();

        var result = @case.Clear(SeniorOfficer, "Onaylandı, serbest bırakıldı.", Now.AddHours(1));

        result.IsSuccess.Should().BeTrue();
        @case.Status.Should().Be(ComplianceCaseStatus.Cleared);
        @case.DecidedByUserId.Should().Be(SeniorOfficer);
        @case.UpdatedAtUtc.Should().Be(Now.AddHours(1));
        @case.DomainEvents.OfType<ComplianceCaseDecidedDomainEvent>().Should().ContainSingle();
    }
}
