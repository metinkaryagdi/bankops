using BankOps.Modules.Approval.Domain;
using BankOps.Shared.Contracts.Approval;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Approval.Infrastructure.Persistence;

/// <summary>
/// Baslangic onay esikleri. Bunlar veri olduklari icin Admin ekranindan degistirilebilir;
/// kural degistiginde KOD DEPLOY EDILMEZ.
/// <para>
/// KARAR NOTU: Idempotency "hic kural yoksa hepsini ekle" degil, <b>kural bazindadir</b>.
/// Onceki hali, sonradan eklenen bir kuralin (ornegin <c>REVERSAL_ALWAYS</c>) mevcut bir
/// veritabanina HIC ulasmamasina yol aciyordu: tek bir kural varken seeder tamamen atlaniyordu.
/// Kimlikler deterministik oldugu icin operatorun degistirdigi esikler EZILMEZ; yalnizca
/// eksik olanlar eklenir.
/// </para>
/// </summary>
internal sealed class ApprovalSeeder(ApprovalDbContext dbContext, ILogger<ApprovalSeeder> logger)
{
    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        var seedRules = BuildSeedRules();

        var existingIds = await dbContext.Rules
            .AsNoTracking()
            .Select(rule => rule.Id)
            .ToListAsync(cancellationToken);

        var missing = seedRules.Where(rule => !existingIds.Contains(rule.Id)).ToList();
        if (missing.Count == 0) return;

        dbContext.Rules.AddRange(missing);
        await dbContext.SaveChangesAsync(cancellationToken);

        logger.LogInformation(
            "Approval kural seti guncellendi: {Count} kural eklendi ({Codes}).",
            missing.Count, string.Join(", ", missing.Select(rule => rule.Code)));
    }

    private static IReadOnlyList<ApprovalRule> BuildSeedRules() =>
        [
            ApprovalRule.Seed(
                Guid.Parse("e1000000-0000-0000-0000-000000000001"),
                "TRANSFER_GT_50K",
                ApprovalRequestTypes.HighValueTransfer,
                minAmount: 50_000m,
                currency: "TRY",
                requiredRole: BankOpsRoles.BranchManager,
                priority: 10,
                description: "50.000 TL ve uzeri transferler sube muduru onayina duser."),

            ApprovalRule.Seed(
                Guid.Parse("e1000000-0000-0000-0000-000000000002"),
                "TRANSFER_GT_500K",
                ApprovalRequestTypes.HighValueTransfer,
                minAmount: 500_000m,
                currency: "TRY",
                requiredRole: BankOpsRoles.ComplianceOfficer,
                priority: 20,
                description: "500.000 TL ve uzeri transferlerde uyum birimi onayi aranir (daha yuksek oncelik)."),

            // Esik 0: hesap kapatma her zaman cift kontrole tabidir.
            ApprovalRule.Seed(
                Guid.Parse("e1000000-0000-0000-0000-000000000006"),
                "ACCOUNT_CLOSURE_ALWAYS",
                ApprovalRequestTypes.AccountClosure,
                minAmount: 0m,
                currency: "TRY",
                requiredRole: BankOpsRoles.BranchManager,
                priority: 10,
                description: "Hesap kapatma her zaman sube muduru onayina duser (esik yok)."),

            // Esik 0: ters kayit her tutarda onaya duser. Bir hatanin duzeltilmesi,
            // hatayi yapan kisinin tek basina alabilecegi bir karar degildir.
            ApprovalRule.Seed(
                Guid.Parse("e1000000-0000-0000-0000-000000000005"),
                "REVERSAL_ALWAYS",
                ApprovalRequestTypes.TransactionReversal,
                minAmount: 0m,
                currency: "TRY",
                requiredRole: BankOpsRoles.BranchManager,
                priority: 10,
                description: "Ters kayit her zaman sube muduru onayina duser (esik yok)."),

            ApprovalRule.Seed(
                Guid.Parse("e1000000-0000-0000-0000-000000000003"),
                "LOAN_GT_100K",
                ApprovalRequestTypes.LoanApplication,
                minAmount: 100_000m,
                currency: "TRY",
                requiredRole: BankOpsRoles.BranchManager,
                priority: 10,
                description: "100.000 TL ve uzeri kredi basvurulari sube muduru onayina duser."),

            ApprovalRule.Seed(
                Guid.Parse("e1000000-0000-0000-0000-000000000004"),
                "COMPLIANCE_RELEASE",
                ApprovalRequestTypes.ComplianceCaseRelease,
                minAmount: 0m,
                currency: "TRY",
                requiredRole: BankOpsRoles.ComplianceOfficer,
                priority: 10,
                description: "Suphe kaydinin kapatilmasi ikinci bir uyum uzmaninin onayini gerektirir.")
        ];
}
