using BankOps.IntegrationTests.Infrastructure;
using BankOps.Modules.Compliance.Domain;
using BankOps.Modules.Compliance.Infrastructure.Persistence;
using BankOps.Shared.Contracts.Compliance;
using BankOps.Shared.Contracts.Ledger;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace BankOps.IntegrationTests;

/// <summary>
/// P2.1 — modul izolasyonunun DAVRANISSAL kaniti.
/// <para>
/// Mimari testler "Compliance, Ledger'in tipini referans alamaz" der; bu derleme zamani
/// bir iddiadir. Burada calisma zamanindaki karsiligi gosterilir: <b>iki modul ayni
/// transaction'i PAYLASMAZ</b>. Compliance kendi transaction'ini geri alsa bile Ledger'in
/// yazdigi kayit yerinde kalir.
/// </para>
/// <para>
/// Bu, modular monolitin bilincli bir sinirlamasidir ve README'de "Approval ile Ledger ayri
/// transaction'lardadir" karar notunun temelidir — outbox tam da bu yuzden gerekli oldu.
/// </para>
/// </summary>
[Collection(BankOpsCollection.Name)]
public sealed class ModuleIsolationTests(BankOpsApiFactory factory)
{
    [Fact]
    public async Task Compliance_transaction_i_geri_alinsa_bile_Ledger_yazimi_yerinde_kalir()
    {
        var teller = await BankOpsClient.SignInAsync(factory, DemoUsers.TellerKadikoy);
        var complianceOfficer = await BankOpsClient.SignInAsync(factory, DemoUsers.ComplianceOfficer);

        // Test kendi hesabini acar: paylasilan demo hesaplarini bloke birakmasin.
        var opened = await teller.PostAsync("/ledger/accounts", new
        {
            ownerName = "Modul Izolasyon Testi",
            kind = "CustomerCurrent",
            currency = "TRY",
            annualInterestRatePercent = 0m
        });

        var accountId = opened.GetProperty("accountId").GetGuid();
        var observationId = Guid.NewGuid();

        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var complianceDb = scope.ServiceProvider.GetRequiredService<ComplianceDbContext>();
            var ledgerService = scope.ServiceProvider.GetRequiredService<ILedgerService>();

            // Baglanti yeniden deneme stratejisi acik oldugu icin elle acilan transaction
            // strateji uzerinden calistirilmalidir (EF Core kurali).
            var strategy = complianceDb.Database.CreateExecutionStrategy();

            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await complianceDb.Database.BeginTransactionAsync();

                complianceDb.Observations.Add(new TransactionObservation(
                    observationId, accountId, opened.GetProperty("accountNumber").GetString()!,
                    Guid.NewGuid(), MovementDirection.Debit, MovementType.Withdrawal,
                    1_000m, "TRY", 0m, null, Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow));

                await complianceDb.SaveChangesAsync();

                // AYNI scope icinde Ledger'a yazilir. Eger transaction paylasilsaydi bu yazim da
                // asagidaki rollback ile geri alinirdi.
                var freeze = await ledgerService.FreezeAccountAsync(new FreezeAccountRequest(
                    RequestId: $"isolation-freeze-{Guid.NewGuid()}",
                    AccountId: accountId,
                    Reason: "Modul izolasyon testi",
                    RequestedByUserId: Guid.NewGuid(),
                    RequestedByModule: "Compliance"));

                freeze.IsSuccess.Should().BeTrue(freeze.IsFailure ? freeze.Error.Message : string.Empty);

                await transaction.RollbackAsync();
            });
        }

        // Compliance yazimi GITTI...
        await using (var scope = factory.Services.CreateAsyncScope())
        {
            var complianceDb = scope.ServiceProvider.GetRequiredService<ComplianceDbContext>();

            (await complianceDb.Observations.AsNoTracking().AnyAsync(o => o.Id == observationId))
                .Should().BeFalse("Compliance kendi transaction'ini geri aldi.");
        }

        // ...ama Ledger yazimi DURUYOR: iki modul ayni transaction'i paylasmaz.
        var account = await complianceOfficer.GetAsync($"/ledger/accounts/{accountId}");

        account.GetProperty("status").GetString()
            .Should().Be("Frozen", "Ledger kendi transaction'inda commit etti; rollback onu etkilemez.");
    }
}
