using BankOps.Modules.BatchOps.Domain;
using BankOps.Shared.Contracts.BatchOps;

namespace BankOps.Modules.BatchOps.Tests;

/// <summary>
/// Gun sonu calisma kaydi. Buradaki asil soru "gun sonu neden yarim kaldi" sorusunun
/// ertesi sabah cevaplanabilmesidir: bir adim patladiginda kalan adimlarin sonucu da
/// kaydedilmeli, calisma asla "Running" olarak asili kalmamalidir.
/// </summary>
public sealed class EndOfDayRunTests
{
    private static readonly DateOnly BusinessDate = new(2026, 3, 15);
    private static readonly Guid Operator = Guid.NewGuid();
    private static readonly DateTimeOffset Start = new(2026, 3, 15, 23, 0, 0, TimeSpan.Zero);

    private static EndOfDayRun Started() =>
        EndOfDayRun.Start(BusinessDate, Operator, isManual: true, Start);

    [Fact]
    public void Yeni_calisma_running_durumunda_baslar()
    {
        var run = Started();

        run.Status.Should().Be(EndOfDayStatus.Running);
        run.CompletedAtUtc.Should().BeNull();
        run.Steps.Should().BeEmpty();
        run.BusinessDate.Should().Be(BusinessDate);
        run.IsManual.Should().BeTrue();
        run.Duration.Should().Be(TimeSpan.Zero, "henuz bitmemis bir calismanin suresi olcumlenemez");
    }

    [Fact]
    public void Bir_adim_patlasa_bile_sonraki_adimlar_kaydedilir()
    {
        var run = Started();

        run.RecordStep("Gunluk faiz tahakkuku", succeeded: false, "Ledger erisilemedi", TimeSpan.FromSeconds(2), Start.AddSeconds(2));
        run.RecordStep("Mutabakat", succeeded: true, "48 yevmiye kaydi dengede", TimeSpan.FromSeconds(3), Start.AddSeconds(5));
        run.RecordStep("Gunluk ozet raporu", succeeded: true, "Rapor uretildi", TimeSpan.FromSeconds(1), Start.AddSeconds(6));

        run.Steps.Should().HaveCount(3);
        run.Steps.Select(s => s.Sequence).Should().Equal(1, 2, 3);
        run.Steps.Count(s => s.Succeeded).Should().Be(2);

        run.Complete(Start.AddSeconds(6)).IsSuccess.Should().BeTrue();

        // Kismi basari "Failed" degildir: mutabakat raporu alinmistir, sabah bir seyler bilinir.
        run.Status.Should().Be(EndOfDayStatus.CompletedWithWarnings);
    }

    [Fact]
    public void Tum_adimlar_basariliysa_calisma_temiz_tamamlanir()
    {
        var run = Started();
        run.RecordStep("Gunluk faiz tahakkuku", true, "ok", TimeSpan.FromSeconds(1), Start.AddSeconds(1));
        run.RecordStep("Mutabakat", true, "ok", TimeSpan.FromSeconds(1), Start.AddSeconds(2));

        run.Complete(Start.AddSeconds(2));

        run.Status.Should().Be(EndOfDayStatus.Completed);
    }

    [Fact]
    public void Tum_adimlar_patlarsa_calisma_failed_olur()
    {
        var run = Started();
        run.RecordStep("Gunluk faiz tahakkuku", false, "hata", TimeSpan.FromSeconds(1), Start.AddSeconds(1));
        run.RecordStep("Mutabakat", false, "hata", TimeSpan.FromSeconds(1), Start.AddSeconds(2));

        run.Complete(Start.AddSeconds(2));

        run.Status.Should().Be(EndOfDayStatus.Failed);
    }

    [Fact]
    public void Ayni_calisma_iki_kez_sonuclandirilamaz()
    {
        var run = Started();
        run.Complete(Start.AddSeconds(5));

        var second = run.Complete(Start.AddSeconds(9));

        second.IsFailure.Should().BeTrue();
        second.Error.Code.Should().Be("batch.eod.already_completed");
        run.CompletedAtUtc.Should().Be(Start.AddSeconds(5), "ilk sonuclanma zamani korunur");
    }

    [Fact]
    public void Takilip_kalan_calisma_kapatilir_ve_tekrar_tamamlanamaz()
    {
        // Surec cokmesi senaryosu: calisma "Running" kalmis, ertesi tetikleme onu kapatir.
        // Aksi halde tek bir cokme, gun sonunun bir daha hic calismamasina sebep olurdu.
        var run = Started();
        run.RecordStep("Gunluk faiz tahakkuku", true, "ok", TimeSpan.FromSeconds(1), Start.AddSeconds(1));

        var closedAt = Start.AddHours(2);
        run.MarkFailed(closedAt);

        run.Status.Should().Be(EndOfDayStatus.Failed);
        run.CompletedAtUtc.Should().Be(closedAt);
        run.Complete(closedAt.AddSeconds(1)).Error.Code.Should().Be("batch.eod.already_completed");
    }

    [Fact]
    public void Calisma_suresi_baslangic_ve_bitis_arasindan_olculur()
    {
        var run = Started();
        run.Complete(Start.AddSeconds(90));

        run.Duration.Should().Be(TimeSpan.FromSeconds(90));
    }

    [Fact]
    public void Adim_suresi_milisaniye_olarak_saklanir()
    {
        var run = Started();

        var step = run.RecordStep(
            "Mutabakat", true, "ok", TimeSpan.FromMilliseconds(2_345), Start.AddSeconds(3));

        step.DurationMs.Should().Be(2_345);
        step.RunId.Should().Be(run.Id);
        step.CompletedAtUtc.Should().Be(Start.AddSeconds(3));
    }

    [Fact]
    public void Adimsiz_calisma_temiz_kabul_edilir()
    {
        var run = Started();

        run.Complete(Start.AddSeconds(1));

        run.Status.Should().Be(EndOfDayStatus.Completed);
    }
}
