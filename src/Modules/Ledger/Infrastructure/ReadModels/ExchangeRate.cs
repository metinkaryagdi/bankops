namespace BankOps.Modules.Ledger.Infrastructure.ReadModels;

/// <summary>
/// Doviz kuru tablosu satiri. Event-sourced DEGILDIR — kur bir olgu degil, bankanin o an
/// UYGULADIGI bir referans degeridir; gecmisi event akisiyla izlenecek bir "karar" degil,
/// duz bir Marten belgesidir (<c>AccountSummary</c> gibi bir INLINE projeksiyon degil, ama
/// ayni sekilde dogrudan okunup yazilan bir belge).
/// <para>
/// <c>Id</c> = <c>"{ForeignCurrency}/TRY"</c> (orn. <c>"USD/TRY"</c>). v1 kapsaminda cevrim
/// yalnizca YABANCI PARA -&gt; TRY yonunde desteklenir (bkz. README "Cok para birimli + FX
/// cevrimi" karar notu); kur da bu yonde tanimlanir: <c>MidRate</c>, 1 birim
/// <see cref="ForeignCurrency"/>'nin kac TRY ettigini gosterir.
/// </para>
/// </summary>
public sealed class ExchangeRate
{
    public string Id { get; set; } = string.Empty;

    public string ForeignCurrency { get; set; } = string.Empty;

    /// <summary>1 birim <see cref="ForeignCurrency"/> = kac TRY (referans/mid kur).</summary>
    public decimal MidRate { get; set; }

    /// <summary>
    /// Bankanin marji, yuzde olarak (orn. 0.5 = %0,5). Musteriye uygulanan kur
    /// <c>MidRate * (1 - SpreadPercent/100)</c>'dir; aradaki fark <c>GL.FX_SPREAD_INCOME</c>'a
    /// gelir yazilir.
    /// </summary>
    public decimal SpreadPercent { get; set; }

    public DateTimeOffset UpdatedAtUtc { get; set; }

    public static string IdFor(string foreignCurrency) => $"{foreignCurrency.ToUpperInvariant()}/TRY";
}
