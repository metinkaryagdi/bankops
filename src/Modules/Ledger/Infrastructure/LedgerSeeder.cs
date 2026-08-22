using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Contracts.Seeding;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Primitives;
using Marten;
using Microsoft.Extensions.Logging;

namespace BankOps.Modules.Ledger.Infrastructure;

/// <summary>
/// Demo defteri. Acilis bakiyeleri BEDAVA YAZILMAZ — her biri sube kasasindan yapilan
/// gercek bir cift tarafli yatirma islemidir. Boylece seed sonrasi mutabakat da temizdir.
/// </summary>
internal sealed class LedgerSeeder(
    LedgerWorkspace workspace,
    IDocumentSession session,
    IClock clock,
    ILogger<LedgerSeeder> logger)
{
    private sealed record GlSeed(
        Guid Id, string Number, string GlCode, AccountKind Kind, Guid BranchId, string Currency = "TRY");

    private sealed record CustomerSeed(
        Guid Id,
        string Number,
        string Owner,
        AccountKind Kind,
        Guid BranchId,
        decimal Rate,
        decimal OpeningBalance,
        string Currency = "TRY");

    public async Task SeedAsync(CancellationToken cancellationToken)
    {
        if (await session.Query<AccountSummary>().AnyAsync(cancellationToken))
        {
            logger.LogDebug("Ledger seed atlandi: hesaplar zaten mevcut.");
            return;
        }

        var now = clock.UtcNow;

        var glAccounts = new[]
        {
            new GlSeed(DemoSeedIds.Accounts.GlBranchCashKadikoy, "GL-CASH-IST001",
                GlAccountCodes.BranchCash, AccountKind.GeneralLedgerAsset, DemoSeedIds.Branches.Kadikoy),
            new GlSeed(DemoSeedIds.Accounts.GlBranchCashBesiktas, "GL-CASH-IST002",
                GlAccountCodes.BranchCash, AccountKind.GeneralLedgerAsset, DemoSeedIds.Branches.Besiktas),
            new GlSeed(DemoSeedIds.Accounts.GlBranchCashCankaya, "GL-CASH-ANK001",
                GlAccountCodes.BranchCash, AccountKind.GeneralLedgerAsset, DemoSeedIds.Branches.Cankaya),
            new GlSeed(DemoSeedIds.Accounts.GlInterestExpense, "GL-INT-EXPENSE",
                GlAccountCodes.InterestExpense, AccountKind.GeneralLedgerExpense, DemoSeedIds.Branches.Kadikoy),
            new GlSeed(DemoSeedIds.Accounts.GlLoanDisbursement, "GL-LOAN-DISB",
                GlAccountCodes.LoanDisbursement, AccountKind.GeneralLedgerAsset, DemoSeedIds.Branches.Kadikoy),
            new GlSeed(DemoSeedIds.Accounts.GlSuspense, "GL-SUSPENSE",
                GlAccountCodes.Suspense, AccountKind.GeneralLedgerLiability, DemoSeedIds.Branches.Kadikoy),

            // FX: yabanci para birimindeki kasa hesaplari yalnizca Kadikoy'de (v1 kapsami,
            // bkz. README "Cok para birimli + FX cevrimi").
            new GlSeed(DemoSeedIds.Accounts.GlBranchCashKadikoyUsd, "GL-CASH-IST001-USD",
                GlAccountCodes.BranchCash, AccountKind.GeneralLedgerAsset, DemoSeedIds.Branches.Kadikoy, "USD"),
            new GlSeed(DemoSeedIds.Accounts.GlBranchCashKadikoyEur, "GL-CASH-IST001-EUR",
                GlAccountCodes.BranchCash, AccountKind.GeneralLedgerAsset, DemoSeedIds.Branches.Kadikoy, "EUR"),
            new GlSeed(DemoSeedIds.Accounts.GlFxSpreadIncome, "GL-FX-INCOME",
                GlAccountCodes.FxSpreadIncome, AccountKind.GeneralLedgerIncome, DemoSeedIds.Branches.Kadikoy)
        };

        var customers = new[]
        {
            new CustomerSeed(DemoSeedIds.Accounts.AyseYilmaz, "TR1000000000001", "Ayse Yilmaz",
                AccountKind.CustomerCurrent, DemoSeedIds.Branches.Kadikoy, 0m, 25_000m),
            new CustomerSeed(DemoSeedIds.Accounts.MehmetDemir, "TR1000000000002", "Mehmet Demir",
                AccountKind.CustomerSavings, DemoSeedIds.Branches.Kadikoy, 32m, 150_000m),
            new CustomerSeed(DemoSeedIds.Accounts.ZeynepKaya, "TR2000000000001", "Zeynep Kaya",
                AccountKind.CustomerCurrent, DemoSeedIds.Branches.Besiktas, 0m, 8_500m),
            new CustomerSeed(DemoSeedIds.Accounts.AcmeLtd, "TR2000000000002", "Acme Lojistik Ltd. Sti.",
                AccountKind.CustomerCurrent, DemoSeedIds.Branches.Besiktas, 0m, 480_000m),
            new CustomerSeed(DemoSeedIds.Accounts.BurakSahin, "TR3000000000001", "Burak Sahin",
                AccountKind.CustomerSavings, DemoSeedIds.Branches.Cankaya, 28m, 62_000m),

            // FX: Ayse'nin DOVIZ hesabi — cevrim demosu/testleri icin.
            // KARAR NOTU: hesap numarasi bilincli olarak "TR9..." ile baslar (diger TRY
            // hesaplarindan sonra siralanir) — aksi halde TransferScenario.CustomerAccountsAsync
            // (AccountNumber'a gore siralayip ILK IKI musteri hesabini doner) bu hesabi
            // Mehmet'in yerine secerdi ve TRY varsayan ONLARCA testi para birimi
            // uyusmazligiyla (ledger.currency_mismatch) kirardi.
            new CustomerSeed(DemoSeedIds.Accounts.AyseYilmazUsd, "TR9000000000001", "Ayse Yilmaz (Doviz)",
                AccountKind.CustomerCurrent, DemoSeedIds.Branches.Kadikoy, 0m, 1_000m, "USD")
        };

        // 1. Faz: hesaplari ac.
        foreach (var gl in glAccounts)
        {
            var opened = Account.Open(
                gl.Id, gl.Number, $"Genel Muhasebe - {gl.GlCode}", gl.Kind, gl.Currency,
                gl.BranchId, gl.GlCode, 0m, DemoSeedIds.Users.Admin, now);

            if (opened.IsFailure)
            {
                logger.LogError("GL hesabi acilamadi {GlCode}: {Error}", gl.GlCode, opened.Error);
                return;
            }

            workspace.StartStream(gl.Id, opened.Value);
        }

        foreach (var customer in customers)
        {
            var opened = Account.Open(
                customer.Id, customer.Number, customer.Owner, customer.Kind, customer.Currency,
                customer.BranchId, glCode: null, customer.Rate, DemoSeedIds.Users.Admin, now);

            if (opened.IsFailure)
            {
                logger.LogError("Musteri hesabi acilamadi {Owner}: {Error}", customer.Owner, opened.Error);
                return;
            }

            workspace.StartStream(customer.Id, opened.Value);
        }

        await workspace.CommitAsync(cancellationToken);

        // 2. Faz: acilis bakiyelerini gercek yatirma islemi olarak isle.
        foreach (var customer in customers.Where(c => c.OpeningBalance > 0m))
        {
            await DepositOpeningBalanceAsync(customer, now, cancellationToken);
        }

        // 3. Faz: doviz kuru tablosu (Marten belgesi, event akisi degil).
        await SeedExchangeRatesAsync(now, cancellationToken);

        logger.LogInformation(
            "Ledger demo verisi olusturuldu: {GlCount} GL hesabi, {CustomerCount} musteri hesabi.",
            glAccounts.Length, customers.Length);
    }

    private async Task SeedExchangeRatesAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        // Musteriye uygulanan kur MidRate * (1 - SpreadPercent/100)'dur; aradaki fark
        // GL.FX_SPREAD_INCOME'a gelir yazilir (bkz. ConvertCurrencyCommand).
        session.Store(
            new ExchangeRate
            {
                Id = ExchangeRate.IdFor("USD"), ForeignCurrency = "USD",
                MidRate = 34.50m, SpreadPercent = 0.5m, UpdatedAtUtc = now
            },
            new ExchangeRate
            {
                Id = ExchangeRate.IdFor("EUR"), ForeignCurrency = "EUR",
                MidRate = 37.20m, SpreadPercent = 0.5m, UpdatedAtUtc = now
            });

        await session.SaveChangesAsync(cancellationToken);
    }

    private async Task DepositOpeningBalanceAsync(
        CustomerSeed customer,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var accountResult = await workspace.LoadAsync(customer.Id, cancellationToken);
        var cashResult = await workspace.LoadBranchCashAsync(customer.BranchId, customer.Currency, cancellationToken);

        if (accountResult.IsFailure || cashResult.IsFailure)
        {
            logger.LogError("Acilis bakiyesi yazilamadi: {Owner}", customer.Owner);
            return;
        }

        var account = accountResult.Value;
        var cash = cashResult.Value;
        var requestId = $"seed:opening:{customer.Id}";
        var transactionId = DeterministicGuid.From(requestId);
        const string reference = "Acilis bakiyesi (demo verisi)";

        var journal = DoubleEntryBookkeeper.ForDeposit(
            transactionId, account.Ref, cash.Ref, customer.OpeningBalance, account.Currency, reference, now);
        if (journal.IsFailure) return;

        var deposited = account.Deposit(
            transactionId, requestId, customer.OpeningBalance, account.Currency,
            cash.Ref, reference, DemoSeedIds.Users.Admin, now);
        if (deposited.IsFailure) return;

        var cashLeg = cash.PostGeneralLedgerLeg(
            transactionId, requestId, PostingDirection.Debit, customer.OpeningBalance, account.Currency,
            $"Acilis bakiyesi karsi bacagi ({account.AccountNumber})", account.Ref, DemoSeedIds.Users.Admin, now);
        if (cashLeg.IsFailure) return;

        workspace.RecordJournal(journal.Value, MovementType.Deposit, account.BranchId, DemoSeedIds.Users.Admin);
        workspace.Append(account, deposited.Value);
        workspace.Append(cash, cashLeg.Value);
        workspace.RegisterProcessed(requestId, "LedgerSeeder", transactionId, account.Id, reference);

        await workspace.CommitAsync(cancellationToken);
    }
}
