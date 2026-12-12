using BankOps.Modules.Compliance.Domain;
using BankOps.Modules.Compliance.Domain.Rules;
using BankOps.Modules.Compliance.Infrastructure;
using BankOps.Modules.Compliance.Tests.Infrastructure;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace BankOps.Modules.Compliance.Tests;

/// <summary>
/// Gozlem saklama politikasi.
/// <para>
/// Buradaki asil iddia bir performans iddiasi degil: <b>temizlik, AML kurallarini
/// sessizce korlestiremez.</b> Kural motoru geriye bakan bir pencere kullanir; o
/// pencerenin icinden satir silinirse tablo kuculur ama dun tetiklenecek bir bulgu
/// bugun tetiklenmez — ve kimse fark etmez.
/// </para>
/// </summary>
public sealed class RetentionPolicyTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid Teller = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static ComplianceRetentionPolicy Policy(
        ComplianceTestDatabase database,
        int retentionDays,
        int historyWindowDays = 30)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                [ComplianceRetentionPolicy.RetentionDaysKey] = retentionDays.ToString()
            })
            .Build();

        return new ComplianceRetentionPolicy(
            database.Context,
            Options.Create(new AmlRuleOptions { HistoryWindowDays = historyWindowDays }),
            configuration);
    }

    private static TransactionObservation Observation(DateTimeOffset at, Guid? transactionId = null) =>
        new(
            Guid.NewGuid(), Account, "TR000000000001", transactionId ?? Guid.NewGuid(),
            MovementDirection.Debit, MovementType.Withdrawal, 5_000m, "TRY",
            balanceAfter: 100_000m, counterpartyAccountId: null, Branch, Teller, at);

    [Fact]
    public async Task Saklama_suresinden_eski_gozlemler_silinir()
    {
        using var database = new ComplianceTestDatabase();
        database.Context.Observations.AddRange(
            Observation(Now.AddDays(-400)),
            Observation(Now.AddDays(-366)),
            Observation(Now.AddDays(-10)));
        await database.Context.SaveChangesAsync();

        var outcome = await Policy(database, retentionDays: 365).ApplyAsync(Now);

        outcome.RemovedCount.Should().Be(2);
        (await database.Context.Observations.CountAsync()).Should().Be(1);
    }

    [Fact]
    public async Task Saklama_suresi_kural_penceresinden_kisaysa_temizlik_calismaz()
    {
        using var database = new ComplianceTestDatabase();
        database.Context.Observations.Add(Observation(Now.AddDays(-400)));
        await database.Context.SaveChangesAsync();

        // 7 gun < 30 gunluk kural penceresi: sessizce yanlis is yapmaktansa acikca atla.
        var outcome = await Policy(database, retentionDays: 7).ApplyAsync(Now);

        outcome.RemovedCount.Should().Be(0);
        outcome.Description.Should().Contain("ATLANDI");
        (await database.Context.Observations.CountAsync()).Should().Be(1, "hiçbir şey silinmemeli");
    }

    [Fact]
    public async Task Saklama_suresi_sifir_veya_negatifse_temizlik_kapalidir()
    {
        using var database = new ComplianceTestDatabase();
        database.Context.Observations.Add(Observation(Now.AddDays(-400)));
        await database.Context.SaveChangesAsync();

        var outcome = await Policy(database, retentionDays: 0).ApplyAsync(Now);

        outcome.RemovedCount.Should().Be(0);
        (await database.Context.Observations.CountAsync()).Should().Be(1);
    }

    [Theory]
    [InlineData(ComplianceCaseStatus.Open)]
    [InlineData(ComplianceCaseStatus.UnderReview)]
    [InlineData(ComplianceCaseStatus.PendingRelease)]
    public async Task Acik_dosyanin_dayandigi_islem_silinmez(ComplianceCaseStatus status)
    {
        using var database = new ComplianceTestDatabase();

        var protectedTransaction = Guid.NewGuid();
        database.Context.Observations.AddRange(
            Observation(Now.AddDays(-400), protectedTransaction),
            Observation(Now.AddDays(-400)));

        var @case = SuspiciousActivityCase.Open(
            "SAR-20250101-0001", Account, "TR000000000001", protectedTransaction,
            "AML.STRUCTURING", "Eşik altı bölme şüphesi", RiskSeverity.High,
            "açıklama", 5_000m, "TRY", Branch, Now.AddDays(-400));

        if (status == ComplianceCaseStatus.UnderReview) @case.AssignToReviewer(Teller, Now);
        if (status == ComplianceCaseStatus.PendingRelease) @case.RequestRelease(Guid.NewGuid(), "not", Now);

        database.Context.Cases.Add(@case);
        await database.Context.SaveChangesAsync();

        var outcome = await Policy(database, retentionDays: 365).ApplyAsync(Now);

        // Inceleme suren bir dosyanin delili, uzerinde calisilirken ortadan kalkmamalidir.
        outcome.RemovedCount.Should().Be(1);
        (await database.Context.Observations.SingleAsync()).TransactionId.Should().Be(protectedTransaction);
    }

    [Fact]
    public async Task Kapanmis_dosyanin_islemi_saklama_suresi_dolunca_silinebilir()
    {
        using var database = new ComplianceTestDatabase();

        var transactionId = Guid.NewGuid();
        database.Context.Observations.Add(Observation(Now.AddDays(-400), transactionId));

        var @case = SuspiciousActivityCase.Open(
            "SAR-20250101-0002", Account, "TR000000000001", transactionId,
            "AML.ROUND_AMOUNT", "Yuvarlak tutar deseni", RiskSeverity.Low,
            "açıklama", 10_000m, "TRY", Branch, Now.AddDays(-400));
        @case.Clear(Teller, "incelendi", Now.AddDays(-390));

        database.Context.Cases.Add(@case);
        await database.Context.SaveChangesAsync();

        var outcome = await Policy(database, retentionDays: 365).ApplyAsync(Now);

        outcome.RemovedCount.Should().Be(1);
        (await database.Context.Observations.CountAsync()).Should().Be(0);
        (await database.Context.Cases.CountAsync()).Should().Be(1, "dosyanın kendisi ayrı bir kayıttır");
    }
}
