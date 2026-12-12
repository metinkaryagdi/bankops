using BankOps.Modules.Compliance.Application.Screening;
using BankOps.Modules.Compliance.Domain.Rules;
using BankOps.Modules.Compliance.Tests.Infrastructure;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Abstractions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace BankOps.Modules.Compliance.Tests;

/// <summary>
/// Gurultu kontrolu: ayni hesapta ayni kural tekrar tetiklendiginde uyum uzmani
/// ikinci bir dosyayla mesgul edilmez. Kayit KAPANDIKTAN sonra ise yeni bulgu
/// yeni dosya acmalidir — aksi halde kapatilan bir hesap sonsuza dek gorunmez olurdu.
/// </summary>
public sealed class CaseDeduplicationTests
{
    private static readonly Guid Account = Guid.NewGuid();
    private static readonly Guid Branch = Guid.NewGuid();
    private static readonly Guid Teller = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 3, 15, 12, 0, 0, TimeSpan.Zero);

    private static MoneyMovementRecordedIntegrationEvent Movement(
        decimal amount,
        Guid? accountId = null,
        Guid? transactionId = null,
        DateTimeOffset? at = null) =>
        new(
            accountId ?? Account, "TR000000000001", transactionId ?? Guid.NewGuid(),
            MovementDirection.Debit, MovementType.Withdrawal, amount, "TRY",
            BalanceAfter: 500_000m, CounterpartyAccountId: null, CounterpartyDescriptor: null,
            Branch, Teller, at ?? Now);

    private static TransactionScreeningHandler Handler(
        ComplianceTestDatabase database,
        RecordingEventBus eventBus) =>
        new(
            database.Context,
            [new RoundAmountRule()],
            Options.Create(new AmlRuleOptions()),
            new FixedClock(Now),
            eventBus,
            NullLogger<TransactionScreeningHandler>.Instance);

    [Fact]
    public async Task Ayni_hesap_ve_kural_icin_ikinci_acik_kayit_acilmaz()
    {
        using var database = new ComplianceTestDatabase();
        var eventBus = new RecordingEventBus();
        var handler = Handler(database, eventBus);

        await handler.Handle(Movement(50_000m), CancellationToken.None);
        await handler.Handle(Movement(80_000m, at: Now.AddMinutes(5)), CancellationToken.None);

        var cases = await database.Context.Cases.ToListAsync();

        cases.Should().ContainSingle("aynı kural aynı hesapta zaten açık bir dosyada izleniyor");
        cases[0].RuleCode.Should().Be("AML.ROUND_AMOUNT");

        // Gozlemler yine de kaydedilir: kural motorunun gecmisi eksilmemelidir.
        (await database.Context.Observations.CountAsync()).Should().Be(2);

        // Duyuru da tek: uyum ekrani ayni bulgu icin iki kez uyarilmaz.
        eventBus.Published.OfType<SuspiciousActivityDetectedIntegrationEvent>().Should().ContainSingle();
    }

    [Fact]
    public async Task Kayit_sonuclandiktan_sonra_yeni_bulgu_yeni_kayit_acar()
    {
        using var database = new ComplianceTestDatabase();
        var handler = Handler(database, new RecordingEventBus());

        await handler.Handle(Movement(50_000m), CancellationToken.None);

        var first = await database.Context.Cases.SingleAsync();
        first.Clear(Guid.NewGuid(), "Müşteri açıklaması yeterli.", Now.AddHours(1));
        await database.Context.SaveChangesAsync();

        await handler.Handle(Movement(80_000m, at: Now.AddHours(2)), CancellationToken.None);

        var cases = await database.Context.Cases.OrderBy(c => c.CreatedAtUtc).ToListAsync();
        cases.Should().HaveCount(2);
        cases[0].Status.Should().Be(ComplianceCaseStatus.Cleared);
        cases[1].Status.Should().Be(ComplianceCaseStatus.Open);
        cases.Select(c => c.CaseNumber).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task Farkli_hesaplar_birbirinin_kaydini_bastirmaz()
    {
        using var database = new ComplianceTestDatabase();
        var handler = Handler(database, new RecordingEventBus());

        await handler.Handle(Movement(50_000m), CancellationToken.None);
        await handler.Handle(Movement(50_000m, accountId: Guid.NewGuid(), at: Now.AddMinutes(1)), CancellationToken.None);

        (await database.Context.Cases.CountAsync()).Should().Be(2);
    }

    [Fact]
    public async Task Ayni_hareket_ikinci_kez_teslim_edilirse_yok_sayilir()
    {
        // Outbox teslimi "en az bir kez"dir; tuketici idempotent olmak ZORUNDADIR.
        using var database = new ComplianceTestDatabase();
        var eventBus = new RecordingEventBus();
        var handler = Handler(database, eventBus);

        var movement = Movement(50_000m);

        await handler.Handle(movement, CancellationToken.None);
        await handler.Handle(movement, CancellationToken.None);

        (await database.Context.Observations.CountAsync()).Should().Be(1);
        (await database.Context.Cases.CountAsync()).Should().Be(1);
        eventBus.Published.Should().ContainSingle();
    }

    [Fact]
    public async Task Kural_tetiklenmezse_kayit_acilmaz_ama_gozlem_yine_de_tutulur()
    {
        using var database = new ComplianceTestDatabase();
        var handler = Handler(database, new RecordingEventBus());

        await handler.Handle(Movement(12_345m), CancellationToken.None);

        (await database.Context.Cases.CountAsync()).Should().Be(0);
        (await database.Context.Observations.CountAsync()).Should().Be(1);
    }
}
