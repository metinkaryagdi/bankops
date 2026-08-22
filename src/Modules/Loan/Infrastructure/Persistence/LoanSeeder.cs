using BankOps.Modules.Loan.Domain;
using BankOps.Shared.Contracts.Seeding;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Loan.Infrastructure.Persistence;

/// <summary>
/// Demo kredi basvurulari. Farkli risk profilleri bilincli olarak secildi:
/// biri temiz gecer, biri onaya duser, biri otomatik reddedilir.
/// </summary>
internal sealed class LoanSeeder(LoanDbContext dbContext, IClock clock, ILogger<LoanSeeder> logger)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await dbContext.Applications.AnyAsync(cancellationToken)) return;

        var now = clock.UtcNow;
        var year = now.Year;

        dbContext.Applications.AddRange(
            // Saglikli profil: dusuk DTI, kisa vade -> yuksek skor, esik altinda kalir.
            LoanApplication.Seed(
                Guid.Parse("f1000000-0000-0000-0000-000000000001"),
                $"KRD-{year}-00001", "Ayse Yilmaz", "10000000001",
                amount: 60_000m, termMonths: 24, rate: 42m,
                income: 85_000m, existingDebt: 0m,
                purpose: "Ev tadilati", DemoSeedIds.Branches.Kadikoy, DemoSeedIds.Users.LoanOfficerKadikoy, now),

            // Esik ustu tutar: skor iyi olsa da sube muduru onayina duser.
            LoanApplication.Seed(
                Guid.Parse("f1000000-0000-0000-0000-000000000002"),
                $"KRD-{year}-00002", "Acme Lojistik Ltd. Sti.", "10000000002",
                amount: 750_000m, termMonths: 48, rate: 39m,
                income: 420_000m, existingDebt: 35_000m,
                purpose: "Arac filosu yenileme", DemoSeedIds.Branches.Kadikoy, DemoSeedIds.Users.LoanOfficerKadikoy, now),

            // Riskli profil: yuksek DTI + uzun vade -> otomatik red beklenir.
            LoanApplication.Seed(
                Guid.Parse("f1000000-0000-0000-0000-000000000003"),
                $"KRD-{year}-00003", "Mehmet Demir", "10000000003",
                amount: 400_000m, termMonths: 72, rate: 45m,
                income: 32_000m, existingDebt: 9_500m,
                purpose: "Borc yapilandirma", DemoSeedIds.Branches.Kadikoy, DemoSeedIds.Users.LoanOfficerKadikoy, now));

        foreach (var entry in dbContext.ChangeTracker.Entries<LoanApplication>())
        {
            entry.Entity.ClearDomainEvents();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Loan demo verisi olusturuldu: 3 basvuru (Draft).");
    }
}
