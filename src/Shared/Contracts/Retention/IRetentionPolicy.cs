namespace BankOps.Shared.Contracts.Retention;

/// <summary>
/// Bir tablonun saklama politikasi.
/// <para>
/// KARAR NOTU: Saklama merkezi bir temizlik job'i olarak yazilmadi. Boyle bir job, her
/// modulun tablosunu ve o tablonun ne zaman silinebilir oldugunu BILMEK zorunda kalirdi —
/// modul sinirini delen en klasik yollardan biri. Bunun yerine sinir tersine cevrildi:
/// <b>her modul kendi verisinin ne kadar sure sakalandigini kendisi soyler</b>, batch tarafi
/// yalnizca sirayi ve kaydi yonetir. Yeni bir tablo eklendiginde temizlik job'ina
/// dokunulmaz; modul kendi politikasini kaydeder.
/// </para>
/// </summary>
public interface IRetentionPolicy
{
    /// <summary>Rapor ve log'da gorunen ad — hedef tablonun tam adi (<c>schema.table</c>).</summary>
    string Name { get; }

    /// <summary>
    /// Verinin kac gun saklanacagi. Politika bunu KENDI konfigurasyonundan okur;
    /// batch tarafi tek bir "global gun sayisi" dayatmaz — bir denetim gozlemi ile bir
    /// okunmus bildirimin omru ayni olmak zorunda degildir.
    /// </summary>
    int RetentionDays { get; }

    Task<RetentionOutcome> ApplyAsync(DateTimeOffset nowUtc, CancellationToken cancellationToken = default);
}

/// <summary>Tek bir politikanin sonucu.</summary>
public sealed record RetentionOutcome(string Name, int RemovedCount, string Description)
{
    public static RetentionOutcome Skipped(string name, string reason) => new(name, 0, reason);
}
