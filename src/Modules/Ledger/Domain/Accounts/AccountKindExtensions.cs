using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Shared.Contracts.Ledger;

namespace BankOps.Modules.Ledger.Domain.Accounts;

public static class AccountKindExtensions
{
    /// <summary>
    /// Hesabin muhasebe niteligi. Bir musteri vadesiz hesabi banka acisindan YUKUMLULUKTUR:
    /// musteri para yatirdiginda bankanin borcu artar (alacak kaydi).
    /// Sube kasasi ise AKTIF: nakit girisinde borc kaydi ile artar.
    /// </summary>
    public static PostingDirection NaturalBalanceDirection(this AccountKind kind) => kind switch
    {
        AccountKind.CustomerCurrent => PostingDirection.Credit,
        AccountKind.CustomerSavings => PostingDirection.Credit,
        AccountKind.GeneralLedgerLiability => PostingDirection.Credit,
        AccountKind.GeneralLedgerIncome => PostingDirection.Credit,
        AccountKind.GeneralLedgerAsset => PostingDirection.Debit,
        AccountKind.GeneralLedgerExpense => PostingDirection.Debit,
        _ => PostingDirection.Credit
    };

    public static bool IsCustomerAccount(this AccountKind kind) =>
        kind is AccountKind.CustomerCurrent or AccountKind.CustomerSavings;

    public static bool IsGeneralLedger(this AccountKind kind) => !kind.IsCustomerAccount();

    /// <summary>
    /// Bir kayit bacaginin bakiyeye etkisi. Nitelik yonu ile ayni yonde kayit bakiyeyi artirir.
    /// </summary>
    public static decimal BalanceImpact(this AccountKind kind, PostingDirection direction, decimal amount) =>
        direction == kind.NaturalBalanceDirection() ? amount : -amount;
}
