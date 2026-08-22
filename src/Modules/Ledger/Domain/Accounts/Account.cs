using BankOps.Modules.Ledger.Domain.Events;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;

namespace BankOps.Modules.Ledger.Domain.Accounts;

/// <summary>
/// Event-sourced hesap aggregate'i.
/// <para>
/// Iki sorumlulugu vardir ve BIRBIRINDEN AYRIDIR:
/// <list type="number">
///   <item><b>Karar (decide):</b> <c>Deposit</c>, <c>InitiateTransfer</c>... — mevcut duruma bakip
///   ya bir event ya da <see cref="Error"/> uretir. Durumu DEGISTIRMEZ.</item>
///   <item><b>Evrim (evolve):</b> <c>Apply(...)</c> — event'i duruma uygular. Is kurali ICERMEZ,
///   cunku gecmis event'ler yeniden oynatilirken bugunun kurallari calismamalidir.</item>
/// </list>
/// Bu ayrim sayesinde kural degistiginde gecmis yeniden yorumlanmaz.
/// </para>
/// <para>Marten konvansiyonu: public <c>Id</c> ve <c>Version</c> yazilabilir olmalidir.</para>
/// </summary>
public sealed class Account
{
    /// <summary>
    /// Bu hesaba dusen para hareketleri: islem kimligi -> (yon, tutar).
    /// Ters kayit kararinin dayanagidir — "bu islem gercekten bu hesaba mi ait, tutari neydi,
    /// yonu neydi" sorularini AGGREGATE'IN KENDISI cevaplar, cagirana guvenmez.
    /// </summary>
    private readonly Dictionary<Guid, MovementFootprint> _movements = [];

    /// <summary>Ters kaydi atilmis islemler. Ayni islem iki kez ters kaydedilemez.</summary>
    private readonly HashSet<Guid> _reversedTransactions = [];

    public Guid Id { get; set; }

    /// <summary>Marten tarafindan doldurulur — stream'deki son event'in versiyonu.</summary>
    public long Version { get; set; }

    public string AccountNumber { get; private set; } = string.Empty;

    public string OwnerName { get; private set; } = string.Empty;

    public AccountKind Kind { get; private set; }

    public string Currency { get; private set; } = Money.DefaultCurrency;

    /// <summary>Defter bakiyesi. Bloke tutar BURADAN DUSULMEZ.</summary>
    public decimal Balance { get; private set; }

    /// <summary>Onay bekleyen transferler icin ayrilan tutar.</summary>
    public decimal HeldAmount { get; private set; }

    public decimal AvailableBalance => Balance - HeldAmount;

    public AccountStatus Status { get; private set; }

    public Guid BranchId { get; private set; }

    /// <summary>Musteri hesaplarinda null; GL hesaplarinda <see cref="GlAccountCodes"/> degeri.</summary>
    public string? GlCode { get; private set; }

    public decimal AnnualInterestRatePercent { get; private set; }

    public DateTimeOffset OpenedAtUtc { get; private set; }

    public DateOnly? LastInterestAccrualDate { get; private set; }

    public bool Exists => !string.IsNullOrEmpty(AccountNumber);

    public AccountRef Ref => new(Id, AccountNumber);

    /// <summary>Bir islemin bu hesaptaki izi: yon ve tutar.</summary>
    private readonly record struct MovementFootprint(PostingDirection Direction, decimal Amount);

    /// <summary>Ters kaydi atilabilecek bir islem mi? (Test ve UI icin salt-okunur sorgu.)</summary>
    public bool CanReverse(Guid originalTransactionId) =>
        Status != AccountStatus.Closed
        && _movements.ContainsKey(originalTransactionId)
        && !_reversedTransactions.Contains(originalTransactionId);

    // ------------------------------------------------------------------ KARAR

    public static Result<AccountOpened> Open(
        Guid accountId,
        string accountNumber,
        string ownerName,
        AccountKind kind,
        string currency,
        Guid branchId,
        string? glCode,
        decimal annualInterestRatePercent,
        Guid openedByUserId,
        DateTimeOffset nowUtc)
    {
        if (string.IsNullOrWhiteSpace(accountNumber))
            return Fail<AccountOpened>("ledger.account.invalid_number", "Hesap numarasi zorunludur.", ErrorType.Validation);

        if (string.IsNullOrWhiteSpace(ownerName))
            return Fail<AccountOpened>("ledger.account.invalid_owner", "Hesap sahibi zorunludur.", ErrorType.Validation);

        if (kind.IsGeneralLedger() && string.IsNullOrWhiteSpace(glCode))
            return Fail<AccountOpened>("ledger.account.gl_code_required", "GL hesabi icin GL kodu zorunludur.", ErrorType.Validation);

        if (kind.IsCustomerAccount() && !string.IsNullOrWhiteSpace(glCode))
            return Fail<AccountOpened>("ledger.account.gl_code_not_allowed", "Musteri hesabina GL kodu atanamaz.", ErrorType.Validation);

        if (annualInterestRatePercent is < 0m or > 100m)
            return Fail<AccountOpened>("ledger.account.invalid_rate", "Faiz orani 0-100 araliginda olmalidir.", ErrorType.Validation);

        return Result.Success(new AccountOpened(
            accountId, accountNumber, ownerName, kind, currency.ToUpperInvariant(),
            branchId, glCode, annualInterestRatePercent, openedByUserId, nowUtc));
    }

    public Result<FundsDeposited> Deposit(
        Guid transactionId,
        string requestId,
        decimal amount,
        string currency,
        AccountRef counterparty,
        string reference,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        var check = EnsureCanPostMovement(amount, currency);
        if (check.IsFailure) return Result.Failure<FundsDeposited>(check.Error);

        return Result.Success(new FundsDeposited(
            Id, AccountNumber, BranchId, transactionId, requestId, amount, Currency,
            counterparty.Id, counterparty.Number, reference, initiatedByUserId, nowUtc));
    }

    public Result<FundsWithdrawn> Withdraw(
        Guid transactionId,
        string requestId,
        decimal amount,
        string currency,
        AccountRef counterparty,
        string reference,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        var check = EnsureCanPostMovement(amount, currency);
        if (check.IsFailure) return Result.Failure<FundsWithdrawn>(check.Error);

        var funds = EnsureSufficientFunds(amount);
        if (funds.IsFailure) return Result.Failure<FundsWithdrawn>(funds.Error);

        return Result.Success(new FundsWithdrawn(
            Id, AccountNumber, BranchId, transactionId, requestId, amount, Currency,
            counterparty.Id, counterparty.Number, reference, initiatedByUserId, nowUtc));
    }

    public Result<TransferInitiated> InitiateTransfer(
        Guid transactionId,
        string requestId,
        AccountRef destination,
        decimal amount,
        string currency,
        string reference,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        if (destination.Id == Id)
            return Fail<TransferInitiated>("ledger.transfer.same_account", "Kaynak ve hedef hesap ayni olamaz.");

        var check = EnsureCanPostMovement(amount, currency);
        if (check.IsFailure) return Result.Failure<TransferInitiated>(check.Error);

        var funds = EnsureSufficientFunds(amount);
        if (funds.IsFailure) return Result.Failure<TransferInitiated>(funds.Error);

        return Result.Success(new TransferInitiated(
            Id, AccountNumber, BranchId, transactionId, requestId, destination.Id, destination.Number,
            amount, Currency, reference, initiatedByUserId, nowUtc));
    }

    /// <summary>
    /// Onaydan sonra bloke tutarin transfere donusmesi. Bloke zaten ayrildigi icin
    /// KULLANILABILIR bakiye tekrar kontrol edilmez; defter bakiyesinin yeterli olmasi aranir.
    /// </summary>
    public Result<TransferInitiated> ReleaseHeldTransfer(
        Guid transactionId,
        string requestId,
        AccountRef destination,
        decimal amount,
        string reference,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        if (Status == AccountStatus.Closed)
            return Fail<TransferInitiated>("ledger.account.closed", "Hesap kapali.");

        if (Balance < amount)
        {
            return Fail<TransferInitiated>(
                "ledger.insufficient_funds",
                $"Onay sonrasi bakiye yetersiz. Bakiye: {Balance:F2}, gereken: {amount:F2}.");
        }

        return Result.Success(new TransferInitiated(
            Id, AccountNumber, BranchId, transactionId, requestId, destination.Id, destination.Number,
            amount, Currency, reference, initiatedByUserId, nowUtc));
    }

    public Result<TransferCompleted> ReceiveTransfer(
        Guid transactionId,
        string requestId,
        AccountRef source,
        decimal amount,
        string currency,
        string reference,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        var check = EnsureCanPostMovement(amount, currency);
        if (check.IsFailure) return Result.Failure<TransferCompleted>(check.Error);

        return Result.Success(new TransferCompleted(
            Id, AccountNumber, BranchId, transactionId, requestId, source.Id, source.Number,
            amount, Currency, reference, initiatedByUserId, nowUtc));
    }

    public Result<TransferHeldForApproval> HoldForApproval(
        Guid transactionId,
        string requestId,
        Guid approvalRequestId,
        AccountRef destination,
        decimal amount,
        string currency,
        string reference,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        if (destination.Id == Id)
            return Fail<TransferHeldForApproval>("ledger.transfer.same_account", "Kaynak ve hedef hesap ayni olamaz.");

        var check = EnsureCanPostMovement(amount, currency);
        if (check.IsFailure) return Result.Failure<TransferHeldForApproval>(check.Error);

        var funds = EnsureSufficientFunds(amount);
        if (funds.IsFailure) return Result.Failure<TransferHeldForApproval>(funds.Error);

        return Result.Success(new TransferHeldForApproval(
            Id, AccountNumber, BranchId, transactionId, requestId, approvalRequestId,
            destination.Id, destination.Number, amount, Currency, reference, initiatedByUserId, nowUtc));
    }

    public Result<TransferRejected> RejectHeldTransfer(
        Guid transactionId,
        Guid approvalRequestId,
        decimal amount,
        string reason,
        Guid decidedByUserId,
        DateTimeOffset nowUtc)
    {
        if (HeldAmount < amount)
        {
            return Fail<TransferRejected>(
                "ledger.hold.not_found",
                "Serbest birakilacak bloke tutar bulunamadi (islem zaten sonuclanmis olabilir).",
                ErrorType.Conflict);
        }

        return Result.Success(new TransferRejected(
            Id, AccountNumber, BranchId, transactionId, approvalRequestId, amount, Currency,
            reason, decidedByUserId, nowUtc));
    }

    public Result<InterestAccrued> AccrueDailyInterest(
        Guid transactionId,
        string requestId,
        DateOnly businessDate,
        Guid interestExpenseAccountId,
        DateTimeOffset nowUtc)
    {
        if (Status != AccountStatus.Active)
            return Fail<InterestAccrued>("ledger.account.not_active", "Hesap aktif degil.");

        if (AnnualInterestRatePercent <= 0m)
            return Fail<InterestAccrued>("ledger.interest.no_rate", "Hesapta faiz orani tanimli degil.");

        if (Balance <= 0m)
            return Fail<InterestAccrued>("ledger.interest.no_balance", "Faiz islenecek bakiye yok.");

        if (LastInterestAccrualDate is not null && LastInterestAccrualDate >= businessDate)
        {
            return Fail<InterestAccrued>(
                "ledger.interest.already_accrued",
                $"{businessDate:yyyy-MM-dd} icin faiz zaten tahakkuk ettirilmis.",
                ErrorType.Conflict);
        }

        // ACT/365 basit gunluk faiz. Gercek bankacilikta gun sayma konvansiyonu urune gore degisir.
        var dailyInterest = decimal.Round(
            Balance * (AnnualInterestRatePercent / 100m) / 365m, 2, MidpointRounding.AwayFromZero);

        if (dailyInterest <= 0m)
            return Fail<InterestAccrued>("ledger.interest.negligible", "Hesaplanan faiz sifira yuvarlandi.");

        return Result.Success(new InterestAccrued(
            Id, AccountNumber, BranchId, transactionId, requestId, dailyInterest, Currency,
            AnnualInterestRatePercent, businessDate, interestExpenseAccountId, nowUtc));
    }

    public Result<ExternalCreditPosted> PostExternalCredit(
        Guid transactionId,
        string requestId,
        decimal amount,
        string currency,
        string sourceModule,
        string reason,
        Guid counterpartyAccountId,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        var check = EnsureCanPostMovement(amount, currency);
        if (check.IsFailure) return Result.Failure<ExternalCreditPosted>(check.Error);

        return Result.Success(new ExternalCreditPosted(
            Id, AccountNumber, BranchId, transactionId, requestId, amount, Currency,
            sourceModule, reason, counterpartyAccountId, initiatedByUserId, nowUtc));
    }

    /// <summary>GL hesabinin karsi bacagi. Sadece genel muhasebe hesaplarinda gecerlidir.</summary>
    public Result<GeneralLedgerPosted> PostGeneralLedgerLeg(
        Guid transactionId,
        string requestId,
        PostingDirection direction,
        decimal amount,
        string currency,
        string reason,
        AccountRef counterparty,
        Guid initiatedByUserId,
        DateTimeOffset nowUtc)
    {
        if (!Exists)
            return Fail<GeneralLedgerPosted>("ledger.account.not_found", "GL hesabi bulunamadi.", ErrorType.NotFound);

        if (!Kind.IsGeneralLedger())
        {
            return Fail<GeneralLedgerPosted>(
                "ledger.gl.not_a_gl_account",
                $"{AccountNumber} bir genel muhasebe hesabi degil.");
        }

        var check = EnsureCanPostMovement(amount, currency, customerAccountOnly: false);
        if (check.IsFailure) return Result.Failure<GeneralLedgerPosted>(check.Error);

        return Result.Success(new GeneralLedgerPosted(
            Id, AccountNumber, BranchId, transactionId, requestId, Kind,
            direction == PostingDirection.Debit ? PostingSide.Debit : PostingSide.Credit,
            amount, Currency, reason, counterparty.Id, counterparty.Number, initiatedByUserId, nowUtc));
    }

    /// <summary>
    /// TERS KAYIT KARARI. Event sourcing'de hatali bir islem SILINMEZ; etkisini nötrleyen
    /// yeni bir kayit atilir.
    /// <para>
    /// Yon ve tutar CAGIRANDAN ALINMAZ, aggregate'in kendi gecmisinden okunur: ters kaydin
    /// orijinal hareketin tam tersi olmasi bu sayede bir "sozlesme" degil, bir INVARIANT olur.
    /// </para>
    /// </summary>
    public Result<TransactionReversed> ReverseMovement(
        Guid transactionId,
        string requestId,
        Guid originalTransactionId,
        string reason,
        Guid approvalRequestId,
        Guid reversedByUserId,
        DateTimeOffset nowUtc)
    {
        if (!Exists)
            return Fail<TransactionReversed>("ledger.account.not_found", "Hesap bulunamadi.", ErrorType.NotFound);

        if (Kind.IsGeneralLedger())
        {
            return Fail<TransactionReversed>(
                "ledger.gl.direct_operation_denied",
                $"{AccountNumber} bir genel muhasebe hesabi; ters kaydin musteri bacagi olamaz.");
        }

        if (Status == AccountStatus.Closed)
            return Fail<TransactionReversed>("ledger.account.closed", "Kapali hesapta ters kayit yapilamaz.");

        if (string.IsNullOrWhiteSpace(reason))
        {
            return Fail<TransactionReversed>(
                "ledger.reversal.reason_required", "Ters kayit gerekcesi zorunludur.", ErrorType.Validation);
        }

        if (!_movements.TryGetValue(originalTransactionId, out var original))
        {
            return Fail<TransactionReversed>(
                "ledger.reversal.transaction_not_on_account",
                $"{originalTransactionId} islemi bu hesaba ait degil; baska bir hesabin islemi ters kaydedilemez.",
                ErrorType.NotFound);
        }

        if (_reversedTransactions.Contains(originalTransactionId))
        {
            return Fail<TransactionReversed>(
                "ledger.reversal.already_reversed",
                $"{originalTransactionId} islemi zaten ters kaydedilmis.",
                ErrorType.Conflict);
        }

        // Ters kayit orijinalin TAM TERSIDIR.
        var reversalDirection = original.Direction == PostingDirection.Debit
            ? PostingDirection.Credit
            : PostingDirection.Debit;

        // Cikis yonlu bir ters kayit (orijinal bir alacaksa) bakiyeyi dusurur; karsiligi olmali.
        if (Kind.BalanceImpact(reversalDirection, original.Amount) < 0m)
        {
            var funds = EnsureSufficientFunds(original.Amount);
            if (funds.IsFailure) return Result.Failure<TransactionReversed>(funds.Error);
        }

        return Result.Success(new TransactionReversed(
            Id, AccountNumber, BranchId, transactionId, requestId, originalTransactionId,
            original.Amount, Currency,
            reversalDirection == PostingDirection.Debit ? PostingSide.Debit : PostingSide.Credit,
            reason, approvalRequestId, reversedByUserId, nowUtc));
    }

    public Result<AccountFrozen> Freeze(string reason, Guid frozenByUserId, string requestedByModule, DateTimeOffset nowUtc)
    {
        if (!Exists) return Fail<AccountFrozen>("ledger.account.not_found", "Hesap bulunamadi.", ErrorType.NotFound);

        if (Status == AccountStatus.Closed)
            return Fail<AccountFrozen>("ledger.account.closed", "Kapali hesap bloke edilemez.");

        if (Status == AccountStatus.Frozen)
            return Fail<AccountFrozen>("ledger.account.already_frozen", "Hesap zaten bloke.", ErrorType.Conflict);

        return Result.Success(new AccountFrozen(Id, AccountNumber, reason, frozenByUserId, requestedByModule, nowUtc));
    }

    public Result<AccountUnfrozen> Unfreeze(string reason, Guid unfrozenByUserId, DateTimeOffset nowUtc)
    {
        if (Status != AccountStatus.Frozen)
            return Fail<AccountUnfrozen>("ledger.account.not_frozen", "Hesap bloke degil.", ErrorType.Conflict);

        return Result.Success(new AccountUnfrozen(Id, AccountNumber, reason, unfrozenByUserId, nowUtc));
    }

    public Result<AccountClosed> Close(string reason, Guid closedByUserId, DateTimeOffset nowUtc)
    {
        if (!Exists) return Fail<AccountClosed>("ledger.account.not_found", "Hesap bulunamadi.", ErrorType.NotFound);

        if (Status == AccountStatus.Closed)
            return Fail<AccountClosed>("ledger.account.already_closed", "Hesap zaten kapali.", ErrorType.Conflict);

        if (Balance != 0m)
        {
            return Fail<AccountClosed>(
                "ledger.account.non_zero_balance",
                $"Bakiyesi sifir olmayan hesap kapatilamaz. Mevcut bakiye: {Balance:F2} {Currency}.");
        }

        if (HeldAmount != 0m)
            return Fail<AccountClosed>("ledger.account.has_holds", "Bloke tutari olan hesap kapatilamaz.");

        return Result.Success(new AccountClosed(Id, AccountNumber, reason, closedByUserId, nowUtc));
    }

    private Result EnsureCanPostMovement(decimal amount, string currency, bool customerAccountOnly = true)
    {
        if (!Exists)
            return Result.Failure(Error.NotFound("ledger.account.not_found", "Hesap bulunamadi."));

        // Anlamsal event'ler (yatirma/cekme/transfer/faiz) SADECE musteri hesaplarina duser.
        // GL bacaklari GeneralLedgerPosted ile islenir. Bu ayrim sayesinde okuma modeli
        // hesabin niteligini event tipinden kesin olarak bilir.
        if (customerAccountOnly && Kind.IsGeneralLedger())
        {
            return Result.Failure(Error.Rule(
                "ledger.gl.direct_operation_denied",
                $"{AccountNumber} bir genel muhasebe hesabi; uzerinde dogrudan musteri islemi yapilamaz."));
        }

        if (Status == AccountStatus.Closed)
            return Result.Failure(Error.Rule("ledger.account.closed", "Hesap kapali; islem yapilamaz."));

        if (Status == AccountStatus.Frozen)
            return Result.Failure(Error.Rule("ledger.account.frozen", "Hesap bloke; islem yapilamaz."));

        if (amount <= 0m)
            return Result.Failure(Error.Validation("ledger.amount.non_positive", "Tutar sifirdan buyuk olmalidir."));

        if (!string.Equals(Currency, currency, StringComparison.OrdinalIgnoreCase))
        {
            return Result.Failure(Error.Rule(
                "ledger.currency_mismatch",
                $"Para birimi uyusmuyor. Hesap: {Currency}, islem: {currency}."));
        }

        return Result.Success();
    }

    private Result EnsureSufficientFunds(decimal amount)
    {
        // KARAR NOTU: v1'de kredili mevduat (overdraft) yok. GL hesaplari bu kontrolden muaftir —
        // sube kasasi gun icinde teknik olarak eksiye dusebilir, mutabakat raporu bunu yakalar.
        if (Kind.IsGeneralLedger()) return Result.Success();

        if (AvailableBalance < amount)
        {
            return Result.Failure(Error.Rule(
                "ledger.insufficient_funds",
                $"Kullanilabilir bakiye yetersiz. Kullanilabilir: {AvailableBalance:F2} {Currency}, " +
                $"istenen: {amount:F2} {Currency}" +
                (HeldAmount > 0m ? $" (bloke: {HeldAmount:F2})" : string.Empty) + "."));
        }

        return Result.Success();
    }

    private static Result<T> Fail<T>(string code, string message, ErrorType type = ErrorType.BusinessRule) =>
        Result.Failure<T>(new Error(code, message, type));

    // ------------------------------------------------------------------ EVRIM (Marten)

    public void Apply(AccountOpened e)
    {
        Id = e.AccountId;
        AccountNumber = e.AccountNumber;
        OwnerName = e.OwnerName;
        Kind = e.Kind;
        Currency = e.Currency;
        BranchId = e.BranchId;
        GlCode = e.GlCode;
        AnnualInterestRatePercent = e.AnnualInterestRatePercent;
        OpenedAtUtc = e.OccurredAtUtc;
        Status = AccountStatus.Active;
        Balance = 0m;
        HeldAmount = 0m;
    }

    public void Apply(FundsDeposited e) =>
        ApplyMovement(e.TransactionId, PostingDirection.Credit, e.Amount);

    public void Apply(FundsWithdrawn e) =>
        ApplyMovement(e.TransactionId, PostingDirection.Debit, e.Amount);

    public void Apply(TransferInitiated e)
    {
        ApplyMovement(e.TransactionId, PostingDirection.Debit, e.Amount);

        // Onay bekleyerek baslamis bir transfer gerceklestiyse blokeyi de dusur.
        if (HeldAmount >= e.Amount) HeldAmount -= e.Amount;
    }

    public void Apply(TransferCompleted e) =>
        ApplyMovement(e.TransactionId, PostingDirection.Credit, e.Amount);

    public void Apply(TransferHeldForApproval e) => HeldAmount += e.Amount;

    public void Apply(TransferRejected e) => HeldAmount = Math.Max(0m, HeldAmount - e.Amount);

    public void Apply(InterestAccrued e)
    {
        ApplyMovement(e.TransactionId, PostingDirection.Credit, e.Amount);
        LastInterestAccrualDate = e.ForBusinessDate;
    }

    public void Apply(ExternalCreditPosted e) =>
        ApplyMovement(e.TransactionId, PostingDirection.Credit, e.Amount);

    public void Apply(GeneralLedgerPosted e) =>
        ApplyMovement(
            e.TransactionId,
            e.Side == PostingSide.Debit ? PostingDirection.Debit : PostingDirection.Credit,
            e.Amount);

    /// <summary>
    /// Ters kayit bakiyeye uygulanir ve orijinal islem "duzeltildi" olarak isaretlenir.
    /// Ters kaydin KENDISI hareket izine YAZILMAZ: bir duzeltmenin duzeltmesi, denetim
    /// izini okunamaz hale getirirdi (gerekirse yeni bir islem yapilir).
    /// </summary>
    public void Apply(TransactionReversed e)
    {
        ApplyPosting(e.Side == PostingSide.Debit ? PostingDirection.Debit : PostingDirection.Credit, e.Amount);
        _reversedTransactions.Add(e.OriginalTransactionId);
    }

    private void ApplyMovement(Guid transactionId, PostingDirection direction, decimal amount)
    {
        ApplyPosting(direction, amount);

        // Ayni islem ayni hesaba iki kez dusmez; yine de son yazan kazansin (replay guvenli).
        _movements[transactionId] = new MovementFootprint(direction, amount);
    }

    public void Apply(AccountFrozen e) => Status = AccountStatus.Frozen;

    public void Apply(AccountUnfrozen e) => Status = AccountStatus.Active;

    public void Apply(AccountClosed e) => Status = AccountStatus.Closed;

    private void ApplyPosting(PostingDirection direction, decimal amount) =>
        Balance += Kind.BalanceImpact(direction, amount);
}
