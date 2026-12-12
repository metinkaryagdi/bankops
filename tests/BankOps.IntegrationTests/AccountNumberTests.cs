using System.Text.RegularExpressions;
using BankOps.IntegrationTests.Infrastructure;

namespace BankOps.IntegrationTests;

/// <summary>
/// P0.4 — hesap numarasi uretiminde yaris kosulu.
/// <para>
/// Onceki surum projeksiyon uzerinden sayim yapiyordu: iki gise ayni anda hesap acinca
/// ayni sayimi gorup ayni numarayi deneyebiliyordu. Sinirli yeniden deneme ve son care
/// olarak RASTGELE bir numara vardi — yani yuksek eszamanlilikta format garantisi de
/// kayboluyordu. Artik numara PostgreSQL sequence'inden gelir.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed partial class AccountNumberTests(BankOpsApiFactory factory)
{
    /// <summary>TR + 4 haneli sube kisa kodu + 8 haneli sira.</summary>
    [GeneratedRegex(@"^TR\d{4}\d{8}$")]
    private static partial Regex AccountNumberFormat();

    [Fact]
    public async Task Elli_paralel_hesap_acma_elli_farkli_ve_deterministik_numara_uretir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);

        const int concurrency = 50;

        var openings = Enumerable.Range(0, concurrency)
            .Select(index => teller.PostAsync("/ledger/accounts", new
            {
                ownerName = $"Yarış Testi {index}",
                kind = "CustomerCurrent",
                currency = "TRY",
                annualInterestRatePercent = 0m
            }));

        var responses = await Task.WhenAll(openings);

        var accountNumbers = responses
            .Select(response => response.GetProperty("accountNumber").GetString()!)
            .ToList();

        accountNumbers.Should().HaveCount(concurrency);

        accountNumbers.Distinct().Should().HaveCount(concurrency,
            "sequence aynı numarayı iki kez veremez.");

        accountNumbers.Should().OnlyContain(number => AccountNumberFormat().IsMatch(number),
            "rastgele fallback kaldırıldı; format her koşulda deterministiktir.");

        // Sube kisa kodu tum hesaplarda ayni olmalidir (hepsi ayni subede acildi).
        accountNumbers.Select(number => number[..6]).Distinct()
            .Should().ContainSingle("aynı şubenin hesapları aynı şube kısa kodunu taşır.");
    }
}
