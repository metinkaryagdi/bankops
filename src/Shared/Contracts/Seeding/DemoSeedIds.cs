namespace BankOps.Shared.Contracts.Seeding;

/// <summary>
/// DEMO/SEED SABITLERI — uretim kodu degildir.
/// <para>
/// KARAR NOTU: Moduller birbirini tanimadigi icin seed verisi arasinda referans kurmanin
/// (ornegin Ledger hesabinin hangi subeye ait oldugu) tek temiz yolu deterministik
/// kimlikleri paylasilan sozlesmede ilan etmektir. Alternatif — her modulun kendi seed'ini
/// calistirip digerini <c>IUserDirectory</c> uzerinden sorgulamasi — baslangic sirasina
/// bagimlilik yaratirdi. Gercek bir sistemde seed verisi zaten olmazdi.
/// </para>
/// </summary>
public static class DemoSeedIds
{
    public static class Branches
    {
        public static readonly Guid Kadikoy = Guid.Parse("b1000000-0000-0000-0000-000000000001");
        public static readonly Guid Besiktas = Guid.Parse("b1000000-0000-0000-0000-000000000002");
        public static readonly Guid Cankaya = Guid.Parse("b1000000-0000-0000-0000-000000000003");
    }

    public static class Users
    {
        public static readonly Guid Admin = Guid.Parse("a1000000-0000-0000-0000-000000000001");
        public static readonly Guid TellerKadikoy = Guid.Parse("a1000000-0000-0000-0000-000000000002");
        public static readonly Guid TellerBesiktas = Guid.Parse("a1000000-0000-0000-0000-000000000003");
        public static readonly Guid LoanOfficerKadikoy = Guid.Parse("a1000000-0000-0000-0000-000000000004");
        public static readonly Guid BranchManagerKadikoy = Guid.Parse("a1000000-0000-0000-0000-000000000005");
        public static readonly Guid BranchManagerBesiktas = Guid.Parse("a1000000-0000-0000-0000-000000000006");
        public static readonly Guid ComplianceOfficer = Guid.Parse("a1000000-0000-0000-0000-000000000007");
        public static readonly Guid BackOffice = Guid.Parse("a1000000-0000-0000-0000-000000000008");

        /// <summary>
        /// Ikinci uyum uzmani BILINCLI olarak eklendi: maker≠checker kuralinin
        /// Compliance akisinda da gercekten denenebilmesi icin iki farkli kisi gerekir.
        /// </summary>
        public static readonly Guid ComplianceOfficerSenior = Guid.Parse("a1000000-0000-0000-0000-000000000009");
    }

    public static class Accounts
    {
        // Musteri hesaplari
        public static readonly Guid AyseYilmaz = Guid.Parse("c1000000-0000-0000-0000-000000000001");
        public static readonly Guid MehmetDemir = Guid.Parse("c1000000-0000-0000-0000-000000000002");
        public static readonly Guid ZeynepKaya = Guid.Parse("c1000000-0000-0000-0000-000000000003");
        public static readonly Guid AcmeLtd = Guid.Parse("c1000000-0000-0000-0000-000000000004");
        public static readonly Guid BurakSahin = Guid.Parse("c1000000-0000-0000-0000-000000000005");

        /// <summary>Ayse Yilmaz'in DOVIZ hesabi — cok para birimli / FX cevrim demosu icin.</summary>
        public static readonly Guid AyseYilmazUsd = Guid.Parse("c1000000-0000-0000-0000-000000000006");

        // Genel muhasebe (GL) hesaplari — sube bazli kasa dahil
        public static readonly Guid GlBranchCashKadikoy = Guid.Parse("d1000000-0000-0000-0000-000000000001");
        public static readonly Guid GlBranchCashBesiktas = Guid.Parse("d1000000-0000-0000-0000-000000000002");
        public static readonly Guid GlBranchCashCankaya = Guid.Parse("d1000000-0000-0000-0000-000000000003");
        public static readonly Guid GlInterestExpense = Guid.Parse("d1000000-0000-0000-0000-000000000004");
        public static readonly Guid GlLoanDisbursement = Guid.Parse("d1000000-0000-0000-0000-000000000005");
        public static readonly Guid GlSuspense = Guid.Parse("d1000000-0000-0000-0000-000000000006");

        // FX: kasa hesaplari yalnizca Kadikoy'de yabanci para biriminde de acilir (v1 kapsami).
        public static readonly Guid GlBranchCashKadikoyUsd = Guid.Parse("d1000000-0000-0000-0000-000000000007");
        public static readonly Guid GlBranchCashKadikoyEur = Guid.Parse("d1000000-0000-0000-0000-000000000008");
        public static readonly Guid GlFxSpreadIncome = Guid.Parse("d1000000-0000-0000-0000-000000000009");
    }

    /// <summary>Tum demo kullanicilarinin sifresi. Sadece Development ortaminda seed edilir.</summary>
    public const string DemoPassword = "BankOps!2025";
}
