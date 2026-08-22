using BankOps.Modules.Compliance.Domain;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Contracts.Seeding;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Compliance.Infrastructure.Persistence;

/// <summary>
/// Demo uyum kuyrugu. Diger seeder'larla ayni idempotent desen kullanilir.
/// <para>
/// NEDEN VAR: Demo acildiginda uyum kuyrugu bombostu; kullanicinin AML ekranini gorebilmek
/// icin once elle islem yapmasi gerekiyordu. Uc farkli siddet seviyesinde acik kayit,
/// ekranin gercekten ne ise yaradigini ilk saniyede gosterir.
/// </para>
/// <para>
/// Kayitlarin yaninda karsilik gelen <see cref="TransactionObservation"/> satirlari da
/// yazilir: kural motoru gecmise bakarak calisir, gozlemsiz bir kayit "nereden cikti bu"
/// sorusunu cevapsiz birakirdi.
/// </para>
/// </summary>
internal sealed class ComplianceSeeder(
    ComplianceDbContext dbContext,
    IClock clock,
    ILogger<ComplianceSeeder> logger)
{
    private static readonly Guid CriticalCaseTransactionId = Guid.Parse("d1000000-0000-0000-0000-000000000001");
    private static readonly Guid HighCaseTransactionId = Guid.Parse("d1000000-0000-0000-0000-000000000002");
    private static readonly Guid MediumCaseTransactionId = Guid.Parse("d1000000-0000-0000-0000-000000000003");

    private static readonly Guid CriticalObservationId = Guid.Parse("d2000000-0000-0000-0000-000000000001");
    private static readonly Guid HighObservationId = Guid.Parse("d2000000-0000-0000-0000-000000000002");
    private static readonly Guid MediumObservationId = Guid.Parse("d2000000-0000-0000-0000-000000000003");

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await dbContext.Cases.AnyAsync(cancellationToken)) return;

        var now = clock.UtcNow;
        var businessDate = clock.BusinessDate;

        // --- Gozlemler: kayitlarin dayandigi para hareketleri -----------------------------
        dbContext.Observations.AddRange(
            new TransactionObservation(
                CriticalObservationId,
                DemoSeedIds.Accounts.AcmeLtd, "TR2000000000002",
                CriticalCaseTransactionId, MovementDirection.Debit, MovementType.TransferOut,
                480_000m, "TRY", 120_000m, DemoSeedIds.Accounts.BurakSahin,
                DemoSeedIds.Branches.Besiktas, DemoSeedIds.Users.TellerBesiktas, now.AddHours(-6)),

            new TransactionObservation(
                HighObservationId,
                DemoSeedIds.Accounts.BurakSahin, "TR3000000000001",
                HighCaseTransactionId, MovementDirection.Debit, MovementType.Withdrawal,
                9_800m, "TRY", 15_400m, null,
                DemoSeedIds.Branches.Cankaya, DemoSeedIds.Users.TellerBesiktas, now.AddHours(-3)),

            new TransactionObservation(
                MediumObservationId,
                DemoSeedIds.Accounts.ZeynepKaya, "TR2000000000001",
                MediumCaseTransactionId, MovementDirection.Credit, MovementType.Deposit,
                50_000m, "TRY", 92_500m, null,
                DemoSeedIds.Branches.Besiktas, DemoSeedIds.Users.TellerBesiktas, now.AddHours(-1)));

        // --- Kayitlar: uc farkli siddet seviyesi ------------------------------------------
        dbContext.Cases.AddRange(
            SuspiciousActivityCase.Open(
                CaseNumber(businessDate, 1),
                DemoSeedIds.Accounts.AcmeLtd, "TR2000000000002",
                CriticalCaseTransactionId,
                "AML.DAILY_LIMIT", "Gunluk cikis limiti asimi",
                RiskSeverity.Critical,
                "Gun icinde 480.000 TRY cikis: gunluk limitin (250.000 TRY) yaklasik iki kati. " +
                "Hesabin islem gecmisiyle uyumsuz.",
                480_000m, "TRY", DemoSeedIds.Branches.Besiktas, now.AddHours(-6)),

            SuspiciousActivityCase.Open(
                CaseNumber(businessDate, 2),
                DemoSeedIds.Accounts.BurakSahin, "TR3000000000001",
                HighCaseTransactionId,
                "AML.STRUCTURING", "Esik alti bolme suphesi",
                RiskSeverity.High,
                "24 saat icinde 10.000 TRY esiginin hemen altinda tekrarlayan cekimler " +
                "(9.800 / 9.500 / 9.900). Bildirim esiginden kacinma gorunumu.",
                9_800m, "TRY", DemoSeedIds.Branches.Cankaya, now.AddHours(-3)),

            SuspiciousActivityCase.Open(
                CaseNumber(businessDate, 3),
                DemoSeedIds.Accounts.ZeynepKaya, "TR2000000000001",
                MediumCaseTransactionId,
                "AML.ROUND_AMOUNT", "Yuvarlak tutar",
                RiskSeverity.Medium,
                "50.000 TRY yuvarlak tutarli yatirma. Tek basina supheli degildir; " +
                "diger sinyallerle birlikte degerlendirilmek uzere kuyruga alindi.",
                50_000m, "TRY", DemoSeedIds.Branches.Besiktas, now.AddHours(-1)));

        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Compliance demo verisi olusturuldu: 3 acik suphe kaydi (Critical/High/Medium) + 3 gozlem.");
    }

    /// <summary>Tarama motoruyla ayni numaralandirma bicimi: <c>SAR-yyyyMMdd-0001</c>.</summary>
    private static string CaseNumber(DateOnly businessDate, int sequence) =>
        $"SAR-{businessDate:yyyyMMdd}-{sequence:D4}";
}
