using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Events;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Tests;

/// <summary>
/// Test kurulumu. Hesaplar GERCEK yoldan kurulur: event uretilir ve <c>Apply</c> ile uygulanir.
/// Durumu dogrudan set eden bir kisayol BILINCLI olarak yok — aksi halde testler
/// aggregate'in kendi evrim mantigini atlar ve yanlis guven verir.
/// </summary>
internal static class TestAccounts
{
    public static readonly Guid BranchId = Guid.Parse("b1000000-0000-0000-0000-0000000000aa");
    public static readonly Guid TellerId = Guid.Parse("a1000000-0000-0000-0000-0000000000bb");
    public static readonly DateTimeOffset Now = new(2026, 3, 15, 10, 0, 0, TimeSpan.Zero);

    public static Account Customer(
        decimal openingBalance = 0m,
        AccountKind kind = AccountKind.CustomerCurrent,
        string currency = "TRY",
        decimal annualRate = 0m,
        string accountNumber = "TR1000000000001",
        Guid? accountId = null,
        Guid? branchId = null)
    {
        var id = accountId ?? Guid.NewGuid();
        var account = new Account();

        var opened = Account.Open(
            id, accountNumber, "Test Müşteri", kind, currency,
            branchId ?? BranchId, glCode: null, annualRate, TellerId, Now);

        opened.IsSuccess.Should().BeTrue(opened.IsFailure ? opened.Error.Message : string.Empty);
        account.Apply(opened.Value);
        account.Version = 1;

        if (openingBalance <= 0m) return account;

        var cash = BranchCash(branchId: branchId ?? BranchId);
        var deposited = account.Deposit(
            Guid.NewGuid(), $"seed-{id}", openingBalance, currency, cash.Ref, "Açılış", TellerId, Now);

        deposited.IsSuccess.Should().BeTrue(deposited.IsFailure ? deposited.Error.Message : string.Empty);
        account.Apply(deposited.Value);
        account.Version = 2;

        return account;
    }

    public static Account BranchCash(string currency = "TRY", Guid? accountId = null, Guid? branchId = null)
    {
        var account = new Account();

        var opened = Account.Open(
            accountId ?? Guid.NewGuid(), "GL-CASH-TEST", "Şube Kasası", AccountKind.GeneralLedgerAsset,
            currency, branchId ?? BranchId, GlAccountCodes.BranchCash, 0m, TellerId, Now);

        account.Apply(opened.Value);
        account.Version = 1;
        return account;
    }

    public static Account InterestExpense(string currency = "TRY")
    {
        var account = new Account();

        var opened = Account.Open(
            Guid.NewGuid(), "GL-INT-EXPENSE", "Faiz Gideri", AccountKind.GeneralLedgerExpense,
            currency, BranchId, GlAccountCodes.InterestExpense, 0m, TellerId, Now);

        account.Apply(opened.Value);
        account.Version = 1;
        return account;
    }

    /// <summary>Uretilen event'i hesaba uygular ve versiyonu ilerletir (Marten davranisinin taklidi).</summary>
    public static Account Evolve(this Account account, object domainEvent)
    {
        switch (domainEvent)
        {
            case FundsDeposited e: account.Apply(e); break;
            case FundsWithdrawn e: account.Apply(e); break;
            case TransferInitiated e: account.Apply(e); break;
            case TransferCompleted e: account.Apply(e); break;
            case TransferHeldForApproval e: account.Apply(e); break;
            case TransferRejected e: account.Apply(e); break;
            case InterestAccrued e: account.Apply(e); break;
            case ExternalCreditPosted e: account.Apply(e); break;
            case GeneralLedgerPosted e: account.Apply(e); break;
            case TransactionReversed e: account.Apply(e); break;
            case AccountFrozen e: account.Apply(e); break;
            case AccountUnfrozen e: account.Apply(e); break;
            case AccountClosed e: account.Apply(e); break;
            default: throw new InvalidOperationException($"Bilinmeyen event tipi: {domainEvent.GetType().Name}");
        }

        account.Version++;
        return account;
    }
}
