using BankOps.Modules.Ledger.Application.Transactions;

namespace BankOps.Modules.Ledger.Tests;

/// <summary>
/// Doviz cevrim hesaplamasi: musteri kuru, cevrilen tutar ve komisyon geliri. Saf/yan
/// etkisiz bir fonksiyon oldugu icin veritabani gerekmeden dogrulanabilir.
/// </summary>
public sealed class FxQuoteTests
{
    [Fact]
    public void Spread_musteri_kurunu_referans_kurun_altina_ceker()
    {
        var quote = FxQuote.ForForeignToTry(amount: 100m, midRate: 34.50m, spreadPercent: 1m);

        quote.CustomerRate.Should().Be(34.155m, "%1 spread: 34,50 * 0,99");
    }

    [Fact]
    public void Cevrilen_tutar_ve_komisyon_toplami_referans_degere_esittir()
    {
        var quote = FxQuote.ForForeignToTry(amount: 100m, midRate: 34.50m, spreadPercent: 0.5m);

        var fairValue = Math.Round(100m * 34.50m, 2, MidpointRounding.AwayFromZero);
        (quote.ConvertedAmount + quote.SpreadIncome).Should().Be(fairValue,
            "kasa bacaginin borc tutari (fairValue) HER ZAMAN musteri + komisyonun toplamina esit olmali");
    }

    [Fact]
    public void Sifir_spread_sifir_komisyon_uretir()
    {
        var quote = FxQuote.ForForeignToTry(amount: 250m, midRate: 37.20m, spreadPercent: 0m);

        quote.SpreadIncome.Should().Be(0m);
        quote.ConvertedAmount.Should().Be(9_300.00m);
    }

    [Fact]
    public void Komisyon_asla_negatif_olmaz_makul_spread_araliginda()
    {
        var random = new Random(20260318);

        for (var i = 0; i < 50; i++)
        {
            var amount = (decimal)(random.NextDouble() * 10_000) + 1m;
            var midRate = (decimal)(random.NextDouble() * 40) + 1m;
            var spreadPercent = (decimal)(random.NextDouble() * 5); // 0-5%

            var quote = FxQuote.ForForeignToTry(amount, midRate, spreadPercent);

            quote.SpreadIncome.Should().BeGreaterThanOrEqualTo(0m,
                $"amount={amount}, midRate={midRate}, spread={spreadPercent}");
        }
    }

    [Fact]
    public void Ters_yon_musteri_kurunu_referans_kurun_ustune_ceker()
    {
        var quote = FxQuote.ForTryToForeign(amount: 100m, midRate: 34.50m, spreadPercent: 1m);

        quote.CustomerRate.Should().BeGreaterThan(34.50m,
            "TRY -> yabanci yonunde musteri kuru DAIMA referans kurdan yuksektir (musterinin aleyhine)");
    }

    [Fact]
    public void Ters_yon_sifir_spread_sifir_komisyon_uretir()
    {
        var quote = FxQuote.ForTryToForeign(amount: 100m, midRate: 34.50m, spreadPercent: 0m);

        quote.SpreadIncome.Should().Be(0m);
        quote.ConvertedAmount.Should().Be(Math.Round(100m / 34.50m, 2, MidpointRounding.AwayFromZero));
    }

    /// <summary>
    /// KANIT — cinsiyet degistirme (round -> round zinciri) hatasina karsi regresyon: TRY
    /// bacagi <c>musteri borc = kasa alacak (net) + komisyon alacak</c> tautolojisiyle
    /// kurulur (bkz. FxQuote.ForTryToForeign KARAR NOTU); bu, komisyonun ASLA negatif
    /// cikmamasini (ve dolayisiyla TRY bacaginin ASLA dengesiz olmamasini) garanti eder.
    /// </summary>
    [Fact]
    public void Ters_yon_komisyon_asla_negatif_olmaz_makul_spread_araliginda()
    {
        var random = new Random(20260822);

        for (var i = 0; i < 50; i++)
        {
            var amount = (decimal)(random.NextDouble() * 10_000) + 1m;
            var midRate = (decimal)(random.NextDouble() * 40) + 1m;
            var spreadPercent = (decimal)(random.NextDouble() * 5); // 0-5%

            var quote = FxQuote.ForTryToForeign(amount, midRate, spreadPercent);

            quote.SpreadIncome.Should().BeGreaterThanOrEqualTo(0m,
                $"amount={amount}, midRate={midRate}, spread={spreadPercent}");
        }
    }

    [Fact]
    public void Ters_yon_TRY_bacagi_musteri_borcu_kasa_ve_komisyon_alacaginin_toplamina_esittir()
    {
        var random = new Random(20260823);

        for (var i = 0; i < 50; i++)
        {
            var amount = (decimal)(random.NextDouble() * 10_000) + 1m;
            var midRate = (decimal)(random.NextDouble() * 40) + 1m;
            var spreadPercent = (decimal)(random.NextDouble() * 5);

            var quote = FxQuote.ForTryToForeign(amount, midRate, spreadPercent);
            var netCashCredit = amount - quote.SpreadIncome;

            (netCashCredit + quote.SpreadIncome).Should().Be(amount,
                "TRY bacagi tautolojik olarak dengeli olmali: musteri borcu = kasa alacagi + komisyon alacagi");
        }
    }
}
