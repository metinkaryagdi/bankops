using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Ledger.Domain.Postings;

/// <summary>Yevmiye bacaginda kullanilan hesap referansi (aggregate'in tamamini tasimamak icin).</summary>
public readonly record struct AccountRef(Guid Id, string Number);

/// <summary>
/// Her para hareketi tipini CIFT TARAFLI bir yevmiye kaydina cevirir.
/// <para>
/// Burasi defterin "muhasebe dili"dir: hangi islemde hangi hesap borclanir, hangisi alacaklanir.
/// Tum uretim yollari <see cref="JournalEntry.Create"/> uzerinden gectigi icin
/// DENGESIZ BIR KAYIT URETMEK YAPISAL OLARAK MUMKUN DEGILDIR.
/// </para>
/// </summary>
public static class DoubleEntryBookkeeper
{
    /// <summary>Nakit yatirma: sube kasasi (aktif) borclanir, musteri hesabi (pasif) alacaklanir.</summary>
    public static Result<JournalEntry> ForDeposit(
        Guid transactionId,
        AccountRef customerAccount,
        AccountRef branchCashAccount,
        decimal amount,
        string currency,
        string reference,
        DateTimeOffset occurredAtUtc) =>
        JournalEntry.Create(transactionId, reference, occurredAtUtc,
        [
            new Posting(branchCashAccount.Id, branchCashAccount.Number, PostingDirection.Debit, amount, currency),
            new Posting(customerAccount.Id, customerAccount.Number, PostingDirection.Credit, amount, currency)
        ]);

    /// <summary>Nakit cekme: musteri hesabi borclanir, sube kasasi alacaklanir.</summary>
    public static Result<JournalEntry> ForWithdrawal(
        Guid transactionId,
        AccountRef customerAccount,
        AccountRef branchCashAccount,
        decimal amount,
        string currency,
        string reference,
        DateTimeOffset occurredAtUtc) =>
        JournalEntry.Create(transactionId, reference, occurredAtUtc,
        [
            new Posting(customerAccount.Id, customerAccount.Number, PostingDirection.Debit, amount, currency),
            new Posting(branchCashAccount.Id, branchCashAccount.Number, PostingDirection.Credit, amount, currency)
        ]);

    /// <summary>Havale/EFT: kaynak hesap borclanir, hedef hesap alacaklanir. Toplam daima sifir.</summary>
    public static Result<JournalEntry> ForTransfer(
        Guid transactionId,
        AccountRef fromAccount,
        AccountRef toAccount,
        decimal amount,
        string currency,
        string reference,
        DateTimeOffset occurredAtUtc)
    {
        if (fromAccount.Id == toAccount.Id)
        {
            return Result.Failure<JournalEntry>(Error.Rule(
                "ledger.transfer.same_account", "Kaynak ve hedef hesap aynı olamaz."));
        }

        return JournalEntry.Create(transactionId, reference, occurredAtUtc,
        [
            new Posting(fromAccount.Id, fromAccount.Number, PostingDirection.Debit, amount, currency),
            new Posting(toAccount.Id, toAccount.Number, PostingDirection.Credit, amount, currency)
        ]);
    }

    /// <summary>Mevduat faizi: faiz gideri (gider) borclanir, musteri hesabi alacaklanir.</summary>
    public static Result<JournalEntry> ForInterestAccrual(
        Guid transactionId,
        AccountRef customerAccount,
        AccountRef interestExpenseAccount,
        decimal amount,
        string currency,
        string reference,
        DateTimeOffset occurredAtUtc) =>
        JournalEntry.Create(transactionId, reference, occurredAtUtc,
        [
            new Posting(interestExpenseAccount.Id, interestExpenseAccount.Number, PostingDirection.Debit, amount, currency),
            new Posting(customerAccount.Id, customerAccount.Number, PostingDirection.Credit, amount, currency)
        ]);

    /// <summary>
    /// TERS KAYIT: orijinal yevmiye kaydinin her bacagi TERS YONDE uretilir.
    /// <para>
    /// Onemli olan sudur: uretilen kayit yine <see cref="JournalEntry.Create"/>'ten gecer.
    /// Yani "ters cevirdim, nasilsa dengelidir" varsayimi YAPILMAZ — denge invariant'i
    /// ters kayit icin de bagimsiz olarak dogrulanir.
    /// </para>
    /// <para>
    /// Tutarlar hicbir sekilde yeniden hesaplanmaz; orijinal bacaklarin tutarlari aynen
    /// kullanilir. Boylece ters kayit orijinalin tam olarak etkisini notrler: ikisinin
    /// isaretli toplami sifirdir.
    /// </para>
    /// </summary>
    public static Result<JournalEntry> ForReversal(
        Guid reversalTransactionId,
        IReadOnlyList<Posting> originalPostings,
        string reference,
        DateTimeOffset occurredAtUtc)
    {
        if (originalPostings.Count == 0)
        {
            return Result.Failure<JournalEntry>(Error.Rule(
                "ledger.reversal.no_original_postings",
                "Ters kaydı alınacak yevmiye kaydının bacakları bulunamadı."));
        }

        var mirrored = originalPostings
            .Select(posting => posting with
            {
                Direction = posting.Direction == PostingDirection.Debit
                    ? PostingDirection.Credit
                    : PostingDirection.Debit
            })
            .ToList();

        return JournalEntry.Create(reversalTransactionId, reference, occurredAtUtc, mirrored);
    }

    /// <summary>
    /// Doviz cevriminin HEDEF (TRY) bacagi: sube kasasi (TRY) borclanir MUSTERI KURUYLA DEGIL
    /// REFERANS (mid) kurla hesaplanan tam deger kadar; musteri hesabi kendi kuruyla alacaklanir;
    /// aradaki fark (varsa) komisyon geliri hesabina alacak yazilir.
    /// <para>
    /// KAYNAK (yabanci para birimi) bacagi ayrica, bu metottan BAGIMSIZ ikinci bir yevmiye
    /// kaydidir — <see cref="ForWithdrawal"/> ile kurulur (musteri doviz hesabindan cikan
    /// tutar TRY'ye hic karismaz, cunku <see cref="JournalEntry.Create"/> tek para birimi
    /// kuralini korur). Iki kaydin toplami ekonomik olarak TEK bir cevrim islemidir ama
    /// defterde iki AYRI, her biri KENDI ICINDE dengeli kayittir — bkz. README
    /// "Cok para birimli + FX cevrimi".
    /// </para>
    /// <para>
    /// Komisyon geliri bacagi yalnizca <paramref name="spreadIncome"/> sifirdan buyukse
    /// eklenir: <see cref="JournalEntry.Create"/> sifir tutarli bacaklari reddeder.
    /// </para>
    /// </summary>
    public static Result<JournalEntry> ForCurrencyConversionCredit(
        Guid transactionId,
        AccountRef branchCashTry,
        AccountRef customerAccount,
        AccountRef fxSpreadIncomeAccount,
        decimal convertedAmount,
        decimal spreadIncome,
        string reference,
        DateTimeOffset occurredAtUtc)
    {
        var postings = new List<Posting>
        {
            new(branchCashTry.Id, branchCashTry.Number, PostingDirection.Debit,
                convertedAmount + spreadIncome, Money.DefaultCurrency),
            new(customerAccount.Id, customerAccount.Number, PostingDirection.Credit,
                convertedAmount, Money.DefaultCurrency)
        };

        if (spreadIncome > 0m)
        {
            postings.Add(new Posting(
                fxSpreadIncomeAccount.Id, fxSpreadIncomeAccount.Number, PostingDirection.Credit,
                spreadIncome, Money.DefaultCurrency));
        }

        return JournalEntry.Create(transactionId, reference, occurredAtUtc, postings);
    }

    /// <summary>
    /// Doviz cevriminin TERS YONU (TRY -&gt; yabanci) icin KAYNAK (TRY) bacagi: musteri TRY
    /// hesabi TAM tutarla borclanir; sube kasasi (TRY) NET tutarla (tam tutar eksi komisyon)
    /// alacaklanir; aradaki fark (varsa) komisyon geliri hesabina alacak yazilir.
    /// <para>
    /// KARAR NOTU — komisyon HER ZAMAN TRY'de kalir, yon ne olursa olsun (bkz. README
    /// "Cok para birimli + FX cevrimi"). Ileri yonde (yabanci -&gt; TRY) komisyonu tasiyan
    /// bacak HEDEF'ti (<see cref="ForCurrencyConversionCredit"/>, musteri alacaklanir);
    /// burada TRY artik KAYNAK oldugu icin komisyonu tasiyan bacak da kaynaga tasindi —
    /// GL.FX_SPREAD_INCOME tek bir para biriminde kalmaya devam eder, ikinci bir GL hesap
    /// TIPI acilmadi.
    /// </para>
    /// <para>
    /// HEDEF (yabanci para birimi) bacagi bu metottan BAGIMSIZ ikinci bir yevmiye kaydidir
    /// ve saf (komisyonsuz) oldugu icin mevcut <see cref="ForDeposit"/> AYNEN yeniden
    /// kullanilir: sube kasasi (yabanci) borclanir, musteri (yabanci) alacaklanir — tutar
    /// musterinin GERCEKTEN aldigi yabanci miktardir (bkz. FxQuote.ForTryToForeign).
    /// </para>
    /// </summary>
    public static Result<JournalEntry> ForCurrencyConversionDebit(
        Guid transactionId,
        AccountRef customerAccountTry,
        AccountRef branchCashTry,
        AccountRef fxSpreadIncomeAccount,
        decimal customerAmount,
        decimal spreadIncome,
        string reference,
        DateTimeOffset occurredAtUtc)
    {
        var postings = new List<Posting>
        {
            new(customerAccountTry.Id, customerAccountTry.Number, PostingDirection.Debit,
                customerAmount, Money.DefaultCurrency),
            new(branchCashTry.Id, branchCashTry.Number, PostingDirection.Credit,
                customerAmount - spreadIncome, Money.DefaultCurrency)
        };

        if (spreadIncome > 0m)
        {
            postings.Add(new Posting(
                fxSpreadIncomeAccount.Id, fxSpreadIncomeAccount.Number, PostingDirection.Credit,
                spreadIncome, Money.DefaultCurrency));
        }

        return JournalEntry.Create(transactionId, reference, occurredAtUtc, postings);
    }

    /// <summary>
    /// Dis kaynakli alacak kaydi (ornegin kredi kullandirimi):
    /// ilgili GL hesabi borclanir, musteri hesabi alacaklanir.
    /// </summary>
    public static Result<JournalEntry> ForExternalCredit(
        Guid transactionId,
        AccountRef glAccount,
        AccountRef customerAccount,
        decimal amount,
        string currency,
        string reference,
        DateTimeOffset occurredAtUtc) =>
        JournalEntry.Create(transactionId, reference, occurredAtUtc,
        [
            new Posting(glAccount.Id, glAccount.Number, PostingDirection.Debit, amount, currency),
            new Posting(customerAccount.Id, customerAccount.Number, PostingDirection.Credit, amount, currency)
        ]);
}
