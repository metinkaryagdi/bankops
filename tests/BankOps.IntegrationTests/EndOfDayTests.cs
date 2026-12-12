using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// P2.1 — gun sonu orkestrasyonu: faiz + mutabakat + rapor, ve ikinci calistirmada
/// idempotent atlama.
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class EndOfDayTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Gun_sonu_uc_adimi_calistirir_ve_ikinci_kez_faizi_tekrar_tahakkuk_ettirmez()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        var first = await backOffice.PostAsync("/operations/end-of-day/run", new { });

        first.GetProperty("status").GetString().Should().Be("Completed");

        var firstSteps = first.GetProperty("steps").EnumerateArray().ToList();
        firstSteps.Should().HaveCount(3, "faiz tahakkuku, mutabakat ve özet raporu.");
        firstSteps.Should().OnlyContain(step => step.GetProperty("succeeded").GetBoolean(),
            "bir adım patlasa bile diğerleri çalışır; burada hepsi başarılı olmalıdır.");

        first.GetProperty("summary").GetProperty("isBalanced").GetBoolean()
            .Should().BeTrue("günün toplam borcu toplam alacağına eşit olmalıdır.");

        // Ikinci calistirma: faiz AYNI is gunu icin tekrar tahakkuk ETTIRILMEZ.
        var second = await backOffice.PostAsync("/operations/end-of-day/run", new { });

        second.GetProperty("status").GetString().Should().Be("Completed");

        var interestStep = second.GetProperty("steps").EnumerateArray()
            .First(step => step.GetProperty("name").GetString()!.Contains("faiz", StringComparison.OrdinalIgnoreCase));

        interestStep.GetProperty("succeeded").GetBoolean().Should().BeTrue();
        interestStep.GetProperty("outcome").GetString()
            .Should().Contain("idempotent", "ikinci çalıştırma faizi atlamalıdır.");

        // Mutabakat her calistirmada YENIDEN yapilir — rapor almak idempotent atlamaya tabi degildir.
        second.GetProperty("summary").GetProperty("isBalanced").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Gun_sonu_calismalari_listelenebilir()
    {
        var backOffice = await BankOpsClient.SignInAsync(factory, DemoUsers.BackOffice);

        await backOffice.PostAsync("/operations/end-of-day/run", new { });

        var runs = await backOffice.GetAsync("/operations/end-of-day/runs");

        runs.EnumerateArray().Should().NotBeEmpty();
        runs.EnumerateArray().Should().OnlyContain(
            run => run.GetProperty("status").GetString() != "Running",
            "tamamlanan çalışmalar 'Running' olarak asılı kalmamalıdır.");
    }
}
