using BankOps.Modules.Identity.Application.Abstractions;
using BankOps.Modules.Identity.Domain;
using BankOps.Shared.Contracts.Seeding;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Identity.Infrastructure.Persistence;

/// <summary>
/// Demo kullanici ve sube verisi. Idempotenttir: var olan kayitlar tekrar eklenmez.
/// Sadece <c>BankOps:SeedDemoData=true</c> iken calisir.
/// </summary>
internal sealed class IdentitySeeder(
    IdentityDbContext dbContext,
    IPasswordHasher passwordHasher,
    IClock clock,
    ILogger<IdentitySeeder> logger)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow;
        var seeded = false;

        if (!await dbContext.Branches.AnyAsync(cancellationToken))
        {
            dbContext.Branches.AddRange(
                Branch.Seed(DemoSeedIds.Branches.Kadikoy, "IST001", "Kadıköy Şubesi", "İstanbul", now),
                Branch.Seed(DemoSeedIds.Branches.Besiktas, "IST002", "Beşiktaş Şubesi", "İstanbul", now),
                Branch.Seed(DemoSeedIds.Branches.Cankaya, "ANK001", "Çankaya Şubesi", "Ankara", now));
            seeded = true;
        }

        if (!await dbContext.Users.AnyAsync(cancellationToken))
        {
            var hash = passwordHasher.Hash(DemoSeedIds.DemoPassword);

            dbContext.Users.AddRange(
                User.Seed(DemoSeedIds.Users.Admin, "admin", "admin@bankops.local",
                    "Sistem Yöneticisi", hash, BankOpsRoles.Admin, null, now),

                User.Seed(DemoSeedIds.Users.TellerKadikoy, "gise.kadikoy", "gise.kadikoy@bankops.local",
                    "Elif Aydın", hash, BankOpsRoles.Teller, DemoSeedIds.Branches.Kadikoy, now),

                User.Seed(DemoSeedIds.Users.TellerBesiktas, "gise.besiktas", "gise.besiktas@bankops.local",
                    "Kerem Öztürk", hash, BankOpsRoles.Teller, DemoSeedIds.Branches.Besiktas, now),

                User.Seed(DemoSeedIds.Users.LoanOfficerKadikoy, "kredi.kadikoy", "kredi.kadikoy@bankops.local",
                    "Deniz Arslan", hash, BankOpsRoles.LoanOfficer, DemoSeedIds.Branches.Kadikoy, now),

                User.Seed(DemoSeedIds.Users.BranchManagerKadikoy, "mudur.kadikoy", "mudur.kadikoy@bankops.local",
                    "Selin Korkmaz", hash, BankOpsRoles.BranchManager, DemoSeedIds.Branches.Kadikoy, now),

                User.Seed(DemoSeedIds.Users.BranchManagerBesiktas, "mudur.besiktas", "mudur.besiktas@bankops.local",
                    "Onur Çelik", hash, BankOpsRoles.BranchManager, DemoSeedIds.Branches.Besiktas, now),

                User.Seed(DemoSeedIds.Users.ComplianceOfficer, "uyum", "uyum@bankops.local",
                    "Merve Doğan", hash, BankOpsRoles.ComplianceOfficer, DemoSeedIds.Branches.Kadikoy, now),

                User.Seed(DemoSeedIds.Users.ComplianceOfficerSenior, "uyum.kidemli", "uyum.kidemli@bankops.local",
                    "Cem Bulut", hash, BankOpsRoles.ComplianceOfficer, DemoSeedIds.Branches.Kadikoy, now),

                User.Seed(DemoSeedIds.Users.BackOffice, "operasyon", "operasyon@bankops.local",
                    "Hakan Yıldız", hash, BankOpsRoles.BackOffice, DemoSeedIds.Branches.Kadikoy, now));

            seeded = true;
        }

        if (!seeded) return;

        // Seed sirasinda domain event yayinlamak istemiyoruz (UserCreated -> Audit gurultusu).
        foreach (var entry in dbContext.ChangeTracker.Entries<User>())
        {
            entry.Entity.ClearDomainEvents();
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        logger.LogInformation("Identity demo verisi oluşturuldu: 3 şube, 9 kullanıcı. Şifre: {Password}",
            DemoSeedIds.DemoPassword);
    }
}
