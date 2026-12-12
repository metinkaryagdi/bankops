using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Events;
using BankOps.Modules.Ledger.Domain.Postings;
using BankOps.Modules.Ledger.Infrastructure;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Events;
using BankOps.Shared.Kernel.Primitives;
using BankOps.Shared.Kernel.Results;
using FluentValidation;
using MediatR;
using Marten;

namespace BankOps.Modules.Ledger.Application.Transactions;

public sealed record ConvertCurrencyResponse(
    Guid SourceTransactionId,
    Guid TargetTransactionId,
    decimal SourceAmount,
    string SourceCurrency,
    decimal AppliedRate,
    decimal ConvertedAmount,
    decimal SpreadIncome,
    decimal SourceBalance,
    decimal TargetBalance,
    bool WasIdempotentReplay);

/// <summary>
/// Doviz cevrimi: musterinin TRY hesabi ile yabanci para birimindeki hesabi arasinda,
/// HER IKI yonde de (yabanci -&gt; TRY, TRY -&gt; yabanci).
/// <para>
/// KARAR NOTU — komisyon geliri (<c>GL.FX_SPREAD_INCOME</c>) yon ne olursa olsun HER ZAMAN
/// TEK bir para biriminde (TRY) tutulur; ikinci bir GL hesap TIPI acilmadi. Bunun yerine
/// komisyonu tasiyan BACAK yone gore degisir: yabanci -&gt; TRY yonunde TRY HEDEF'tir ve
/// komisyon musteri alacaklandirilirken kesilir (<see cref="DoubleEntryBookkeeper.ForCurrencyConversionCredit"/>);
/// TRY -&gt; yabanci yonunde TRY artik KAYNAK'tir ve komisyon musteri borclandirilirken
/// kesilir (<see cref="DoubleEntryBookkeeper.ForCurrencyConversionDebit"/>). Iki durumda da
/// yabanci para bacagi SAF'tir (komisyonsuz) — <see cref="JournalEntry.Create"/>'in tek para
/// birimi kurali hicbir zaman gevsemez, cevrim iki AYRI dengeli kayitla modellenmeye devam
/// eder. Bkz. README "Cok para birimli + FX cevrimi".
/// </para>
/// </summary>
public sealed record ConvertCurrencyCommand(
    string RequestId,
    Guid SourceAccountId,
    Guid TargetAccountId,
    decimal Amount,
    string Reference) : IRequest<Result<ConvertCurrencyResponse>>;

public sealed class ConvertCurrencyCommandValidator : AbstractValidator<ConvertCurrencyCommand>
{
    public ConvertCurrencyCommandValidator()
    {
        RuleFor(x => x.RequestId).NotEmpty().MaximumLength(128);
        RuleFor(x => x.SourceAccountId).NotEmpty();
        RuleFor(x => x.TargetAccountId).NotEmpty();
        RuleFor(x => x.Amount).GreaterThan(0m).LessThanOrEqualTo(10_000_000m);
        RuleFor(x => x.Reference).NotEmpty().MaximumLength(200);
    }
}

internal sealed class ConvertCurrencyCommandHandler(
    LedgerWorkspace workspace,
    ComplianceGuard complianceGuard,
    ICurrentUser currentUser,
    IClock clock,
    IEventBus eventBus)
    : IRequestHandler<ConvertCurrencyCommand, Result<ConvertCurrencyResponse>>
{
    public async Task<Result<ConvertCurrencyResponse>> Handle(
        ConvertCurrencyCommand request, CancellationToken cancellationToken)
    {
        var replay = await TryReplayAsync(request.RequestId, cancellationToken);
        if (replay is not null) return replay;

        if (request.SourceAccountId == request.TargetAccountId)
        {
            return Result.Failure<ConvertCurrencyResponse>(Error.Rule(
                "ledger.fx.same_account", "Kaynak ve hedef hesap aynı olamaz."));
        }

        var sourceResult = await workspace.LoadAsync(request.SourceAccountId, cancellationToken);
        if (sourceResult.IsFailure) return Result.Failure<ConvertCurrencyResponse>(sourceResult.Error);
        var source = sourceResult.Value;

        var targetResult = await workspace.LoadAsync(request.TargetAccountId, cancellationToken);
        if (targetResult.IsFailure) return Result.Failure<ConvertCurrencyResponse>(targetResult.Error);
        var target = targetResult.Value;

        var access = LedgerAuthorization.EnsureBranchAccess(currentUser, source.BranchId);
        if (access.IsFailure) return Result.Failure<ConvertCurrencyResponse>(access.Error);

        var sourceIsTry = string.Equals(source.Currency, Money.DefaultCurrency, StringComparison.Ordinal);
        var targetIsTry = string.Equals(target.Currency, Money.DefaultCurrency, StringComparison.Ordinal);

        // Gecerli yon: TAM OLARAK biri TRY olmali (yabanci->TRY YA DA TRY->yabanci). Ikisi
        // de TRY ya da ikisi de yabanci ise (orn. USD->EUR) desteklenmez — kur tablosu
        // yalnizca "{yabanci}/TRY" cifti icin tanimlidir (bkz. ExchangeRate.IdFor).
        if (sourceIsTry == targetIsTry)
        {
            return Result.Failure<ConvertCurrencyResponse>(Error.Rule(
                "ledger.fx.unsupported_direction",
                $"Çevrim yalnızca TRY ile yabancı para birimi arasında desteklenir. " +
                $"Kaynak: {source.Currency}, hedef: {target.Currency}."));
        }

        // Cikis yonlu hareket: acik ve kritik bir uyum kaydi varsa para cikamaz (Withdraw ile ayni kural).
        var compliance = await complianceGuard.EnsureOutgoingAllowedAsync(
            source.Id, source.AccountNumber, cancellationToken);
        if (compliance.IsFailure) return Result.Failure<ConvertCurrencyResponse>(compliance.Error);

        var foreignCurrency = sourceIsTry ? target.Currency : source.Currency;

        var rate = await workspace.Session.LoadAsync<ExchangeRate>(
            ExchangeRate.IdFor(foreignCurrency), cancellationToken);

        if (rate is null)
        {
            return Result.Failure<ConvertCurrencyResponse>(Error.NotFound(
                "ledger.fx.rate_not_found", $"{foreignCurrency} için tanımlı bir kur bulunamadı."));
        }

        var sourceCashResult = await workspace.LoadBranchCashAsync(
            source.BranchId, source.Currency, cancellationToken);
        if (sourceCashResult.IsFailure) return Result.Failure<ConvertCurrencyResponse>(sourceCashResult.Error);
        var sourceCash = sourceCashResult.Value;

        var targetCashResult = await workspace.LoadBranchCashAsync(
            source.BranchId, target.Currency, cancellationToken);
        if (targetCashResult.IsFailure) return Result.Failure<ConvertCurrencyResponse>(targetCashResult.Error);
        var targetCash = targetCashResult.Value;

        var spreadIncomeResult = await workspace.LoadGlAsync(GlAccountCodes.FxSpreadIncome, cancellationToken);
        if (spreadIncomeResult.IsFailure) return Result.Failure<ConvertCurrencyResponse>(spreadIncomeResult.Error);
        var spreadIncome = spreadIncomeResult.Value;

        var now = clock.UtcNow;
        var sourceTransactionId = DeterministicGuid.From("ledger.fx.out", request.RequestId);
        var targetTransactionId = DeterministicGuid.From("ledger.fx.in", request.RequestId);

        return sourceIsTry
            ? await HandleTryToForeignAsync(
                request, source, target, sourceCash, targetCash, spreadIncome, rate,
                sourceTransactionId, targetTransactionId, now, cancellationToken)
            : await HandleForeignToTryAsync(
                request, source, target, sourceCash, targetCash, spreadIncome, rate,
                sourceTransactionId, targetTransactionId, now, cancellationToken);
    }

    /// <summary>Ileri yon: yabanci para -&gt; TRY. TRY HEDEF'tir, komisyonu HEDEF bacak tasir.</summary>
    private async Task<Result<ConvertCurrencyResponse>> HandleForeignToTryAsync(
        ConvertCurrencyCommand request, Account source, Account target, Account sourceCash, Account targetCash,
        Account spreadIncome, ExchangeRate rate, Guid sourceTransactionId, Guid targetTransactionId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var quote = FxQuote.ForForeignToTry(request.Amount, rate.MidRate, rate.SpreadPercent);

        var sourceReference =
            $"{request.Reference} (döviz çevrimi: {request.Amount:F2} {source.Currency} -> " +
            $"{quote.ConvertedAmount:F2} TRY, kur {quote.CustomerRate:F4})";

        var targetReference =
            $"{request.Reference} (döviz çevrimi: {request.Amount:F2} {source.Currency} hesabından)";

        // 1) KAYNAK bacak (yabanci para birimi) — Withdraw ile AYNI desen, ikinci bir para
        //    birimine hic karismaz (bkz. ForCurrencyConversionCredit KARAR NOTU).
        var sourceJournal = DoubleEntryBookkeeper.ForWithdrawal(
            sourceTransactionId, source.Ref, sourceCash.Ref, request.Amount, source.Currency,
            sourceReference, now);
        if (sourceJournal.IsFailure) return Result.Failure<ConvertCurrencyResponse>(sourceJournal.Error);

        var withdrawn = source.Withdraw(
            sourceTransactionId, request.RequestId, request.Amount, source.Currency,
            sourceCash.Ref, sourceReference, currentUser.UserId, now);
        if (withdrawn.IsFailure) return Result.Failure<ConvertCurrencyResponse>(withdrawn.Error);

        var sourceCashLeg = sourceCash.PostGeneralLedgerLeg(
            sourceTransactionId, request.RequestId, PostingDirection.Credit, request.Amount, source.Currency,
            $"Döviz çevrimi karşı bacağı ({source.AccountNumber})", source.Ref, currentUser.UserId, now);
        if (sourceCashLeg.IsFailure) return Result.Failure<ConvertCurrencyResponse>(sourceCashLeg.Error);

        // 2) HEDEF bacak (TRY) — kasa (mid kur degeri) borc, musteri (musteri kuru) alacak,
        //    fark (varsa) komisyon gelirine alacak.
        var targetJournal = DoubleEntryBookkeeper.ForCurrencyConversionCredit(
            targetTransactionId, targetCash.Ref, target.Ref, spreadIncome.Ref,
            quote.ConvertedAmount, quote.SpreadIncome, targetReference, now);
        if (targetJournal.IsFailure) return Result.Failure<ConvertCurrencyResponse>(targetJournal.Error);

        var deposited = target.Deposit(
            targetTransactionId, request.RequestId, quote.ConvertedAmount, Money.DefaultCurrency,
            targetCash.Ref, targetReference, currentUser.UserId, now);
        if (deposited.IsFailure) return Result.Failure<ConvertCurrencyResponse>(deposited.Error);

        var targetCashLeg = targetCash.PostGeneralLedgerLeg(
            targetTransactionId, request.RequestId, PostingDirection.Debit,
            quote.ConvertedAmount + quote.SpreadIncome, Money.DefaultCurrency,
            $"Döviz çevrimi karşı bacağı ({target.AccountNumber})", target.Ref, currentUser.UserId, now);
        if (targetCashLeg.IsFailure) return Result.Failure<ConvertCurrencyResponse>(targetCashLeg.Error);

        Result<GeneralLedgerPosted>? spreadLeg = null;
        if (quote.SpreadIncome > 0m)
        {
            var spreadLegResult = spreadIncome.PostGeneralLedgerLeg(
                targetTransactionId, request.RequestId, PostingDirection.Credit, quote.SpreadIncome,
                Money.DefaultCurrency, $"Döviz çevrim komisyonu ({source.AccountNumber})", target.Ref,
                currentUser.UserId, now);
            if (spreadLegResult.IsFailure) return Result.Failure<ConvertCurrencyResponse>(spreadLegResult.Error);
            spreadLeg = spreadLegResult;
        }

        // 3) Tek transaction: iki AYRI (her biri kendi icinde dengeli) yevmiye kaydi +
        //    dort hesap appendi + tek idempotency belgesi.
        workspace.RecordJournal(sourceJournal.Value, MovementType.Withdrawal, source.BranchId, currentUser.UserId);
        workspace.RecordJournal(targetJournal.Value, MovementType.Deposit, target.BranchId, currentUser.UserId);

        workspace.Append(source, withdrawn.Value);
        workspace.Append(sourceCash, sourceCashLeg.Value);
        workspace.Append(target, deposited.Value);
        workspace.Append(targetCash, targetCashLeg.Value);
        if (spreadLeg is not null) workspace.Append(spreadIncome, spreadLeg.Value);

        workspace.RegisterProcessed(
            request.RequestId, nameof(ConvertCurrencyCommand), sourceTransactionId, source.Id,
            $"{request.Amount:F2} {source.Currency} -> {quote.ConvertedAmount:F2} TRY (kur {quote.CustomerRate:F4})");

        source.Apply(withdrawn.Value);
        target.Apply(deposited.Value);

        await eventBus.PublishAsync(new MoneyMovementRecordedIntegrationEvent(
            source.Id, source.AccountNumber, sourceTransactionId, MovementDirection.Debit, MovementType.Withdrawal,
            request.Amount, source.Currency, source.Balance, target.Id, target.AccountNumber,
            source.BranchId, currentUser.UserId, now), cancellationToken);

        await eventBus.PublishAsync(new MoneyMovementRecordedIntegrationEvent(
            target.Id, target.AccountNumber, targetTransactionId, MovementDirection.Credit, MovementType.Deposit,
            quote.ConvertedAmount, target.Currency, target.Balance, source.Id, source.AccountNumber,
            target.BranchId, currentUser.UserId, now), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new ConvertCurrencyResponse(
            sourceTransactionId, targetTransactionId, request.Amount, source.Currency, quote.CustomerRate,
            quote.ConvertedAmount, quote.SpreadIncome, source.Balance, target.Balance, WasIdempotentReplay: false));
    }

    /// <summary>
    /// Ters yon: TRY -&gt; yabanci para. TRY artik KAYNAK'tir, komisyonu bu yuzden KAYNAK
    /// bacak tasir (<see cref="DoubleEntryBookkeeper.ForCurrencyConversionDebit"/>); HEDEF
    /// (yabanci) bacak saftir ve mevcut <see cref="DoubleEntryBookkeeper.ForDeposit"/> AYNEN
    /// yeniden kullanilir — yeni bir factory gerekmedi.
    /// </summary>
    private async Task<Result<ConvertCurrencyResponse>> HandleTryToForeignAsync(
        ConvertCurrencyCommand request, Account source, Account target, Account sourceCash, Account targetCash,
        Account spreadIncome, ExchangeRate rate, Guid sourceTransactionId, Guid targetTransactionId,
        DateTimeOffset now, CancellationToken cancellationToken)
    {
        var quote = FxQuote.ForTryToForeign(request.Amount, rate.MidRate, rate.SpreadPercent);

        var sourceReference =
            $"{request.Reference} (döviz çevrimi: {request.Amount:F2} TRY -> " +
            $"{quote.ConvertedAmount:F2} {target.Currency}, kur {quote.CustomerRate:F4})";

        var targetReference =
            $"{request.Reference} (döviz çevrimi: {request.Amount:F2} TRY hesabından)";

        // 1) KAYNAK bacak (TRY) — musteri TAM tutarla borclanir, kasa NET (tam - komisyon)
        //    tutarla alacaklanir, fark (varsa) komisyon gelirine alacak.
        var sourceJournal = DoubleEntryBookkeeper.ForCurrencyConversionDebit(
            sourceTransactionId, source.Ref, sourceCash.Ref, spreadIncome.Ref,
            request.Amount, quote.SpreadIncome, sourceReference, now);
        if (sourceJournal.IsFailure) return Result.Failure<ConvertCurrencyResponse>(sourceJournal.Error);

        var withdrawn = source.Withdraw(
            sourceTransactionId, request.RequestId, request.Amount, Money.DefaultCurrency,
            sourceCash.Ref, sourceReference, currentUser.UserId, now);
        if (withdrawn.IsFailure) return Result.Failure<ConvertCurrencyResponse>(withdrawn.Error);

        var sourceCashLeg = sourceCash.PostGeneralLedgerLeg(
            sourceTransactionId, request.RequestId, PostingDirection.Credit,
            request.Amount - quote.SpreadIncome, Money.DefaultCurrency,
            $"Döviz çevrimi karşı bacağı ({source.AccountNumber})", source.Ref, currentUser.UserId, now);
        if (sourceCashLeg.IsFailure) return Result.Failure<ConvertCurrencyResponse>(sourceCashLeg.Error);

        Result<GeneralLedgerPosted>? spreadLeg = null;
        if (quote.SpreadIncome > 0m)
        {
            var spreadLegResult = spreadIncome.PostGeneralLedgerLeg(
                sourceTransactionId, request.RequestId, PostingDirection.Credit, quote.SpreadIncome,
                Money.DefaultCurrency, $"Döviz çevrim komisyonu ({source.AccountNumber})", source.Ref,
                currentUser.UserId, now);
            if (spreadLegResult.IsFailure) return Result.Failure<ConvertCurrencyResponse>(spreadLegResult.Error);
            spreadLeg = spreadLegResult;
        }

        // 2) HEDEF bacak (yabanci para birimi) — SAF, mevcut ForDeposit ile AYNI desen:
        //    kasa (yabanci) borclanir, musteri (yabanci) alacaklanir. TRY'ye hic karismaz.
        var targetJournal = DoubleEntryBookkeeper.ForDeposit(
            targetTransactionId, target.Ref, targetCash.Ref, quote.ConvertedAmount, target.Currency,
            targetReference, now);
        if (targetJournal.IsFailure) return Result.Failure<ConvertCurrencyResponse>(targetJournal.Error);

        var deposited = target.Deposit(
            targetTransactionId, request.RequestId, quote.ConvertedAmount, target.Currency,
            targetCash.Ref, targetReference, currentUser.UserId, now);
        if (deposited.IsFailure) return Result.Failure<ConvertCurrencyResponse>(deposited.Error);

        var targetCashLeg = targetCash.PostGeneralLedgerLeg(
            targetTransactionId, request.RequestId, PostingDirection.Debit, quote.ConvertedAmount, target.Currency,
            $"Döviz çevrimi karşı bacağı ({target.AccountNumber})", target.Ref, currentUser.UserId, now);
        if (targetCashLeg.IsFailure) return Result.Failure<ConvertCurrencyResponse>(targetCashLeg.Error);

        // 3) Tek transaction: iki AYRI (her biri kendi icinde dengeli) yevmiye kaydi +
        //    dort hesap appendi + tek idempotency belgesi.
        workspace.RecordJournal(sourceJournal.Value, MovementType.Withdrawal, source.BranchId, currentUser.UserId);
        workspace.RecordJournal(targetJournal.Value, MovementType.Deposit, target.BranchId, currentUser.UserId);

        workspace.Append(source, withdrawn.Value);
        workspace.Append(sourceCash, sourceCashLeg.Value);
        if (spreadLeg is not null) workspace.Append(spreadIncome, spreadLeg.Value);
        workspace.Append(target, deposited.Value);
        workspace.Append(targetCash, targetCashLeg.Value);

        workspace.RegisterProcessed(
            request.RequestId, nameof(ConvertCurrencyCommand), sourceTransactionId, source.Id,
            $"{request.Amount:F2} TRY -> {quote.ConvertedAmount:F2} {target.Currency} (kur {quote.CustomerRate:F4})");

        source.Apply(withdrawn.Value);
        target.Apply(deposited.Value);

        await eventBus.PublishAsync(new MoneyMovementRecordedIntegrationEvent(
            source.Id, source.AccountNumber, sourceTransactionId, MovementDirection.Debit, MovementType.Withdrawal,
            request.Amount, source.Currency, source.Balance, target.Id, target.AccountNumber,
            source.BranchId, currentUser.UserId, now), cancellationToken);

        await eventBus.PublishAsync(new MoneyMovementRecordedIntegrationEvent(
            target.Id, target.AccountNumber, targetTransactionId, MovementDirection.Credit, MovementType.Deposit,
            quote.ConvertedAmount, target.Currency, target.Balance, source.Id, source.AccountNumber,
            target.BranchId, currentUser.UserId, now), cancellationToken);

        await workspace.CommitAsync(cancellationToken);

        return Result.Success(new ConvertCurrencyResponse(
            sourceTransactionId, targetTransactionId, request.Amount, source.Currency, quote.CustomerRate,
            quote.ConvertedAmount, quote.SpreadIncome, source.Balance, target.Balance, WasIdempotentReplay: false));
    }

    private async Task<Result<ConvertCurrencyResponse>?> TryReplayAsync(
        string requestId, CancellationToken cancellationToken)
    {
        var processed = await workspace.FindProcessedAsync(requestId, cancellationToken);
        if (processed is null) return null;

        // Ayrintili kur/miktar bilgisini yeniden hesaplamiyoruz — bir tekrar teslimin tek
        // sozu "bu istek zaten islendi, yeni kayit URETILMEDI" olmalidir (bkz. CashMovement.TryReplayAsync).
        return Result.Success(new ConvertCurrencyResponse(
            processed.TransactionId, processed.TransactionId, 0m, string.Empty, 0m, 0m, 0m, 0m, 0m,
            WasIdempotentReplay: true));
    }
}

/// <summary>
/// Saf hesaplama: musteri kuru, cevrilen tutar ve komisyon geliri. Domain katmaninda degil
/// (Marten belgesine bagli oldugu icin Infrastructure/Application sinirinda), ama test
/// edilebilirlik icin AYRI ve SAF (yan etkisiz) tutulur.
/// <para>
/// Iki yon icin AYRI metotlar vardir — ayni formulun ters cevrilmis hali degildir, cunku
/// hangi tutarin "musterinin verdigi" hangisinin "musterinin aldigi" oldugu yon degistikce
/// yer degistirir. Ikisi de ayni ilkeyi korur: komisyon iki BAGIMSIZ yuvarlamanin degil,
/// ZATEN yuvarlanmis iki tutarin farkidir — boylece yevmiye kaydi KURUSUNA kadar dengeli cikar.
/// </para>
/// </summary>
public static class FxQuote
{
    /// <summary>
    /// Yabanci para -&gt; TRY. <paramref name="amount"/> musterinin verdigi yabanci tutardir;
    /// <c>ConvertedAmount</c> musterinin aldigi TRY tutaridir (musteri kuruyla, referans
    /// kurdan dusuk).
    /// </summary>
    public static FxQuoteResult ForForeignToTry(decimal amount, decimal midRate, decimal spreadPercent)
    {
        var customerRate = midRate * (1 - spreadPercent / 100m);
        var fairValueAmount = decimal.Round(amount * midRate, 2, MidpointRounding.AwayFromZero);
        var convertedAmount = decimal.Round(amount * customerRate, 2, MidpointRounding.AwayFromZero);

        // Fark TAM SAYIYLA (kurus) hesaplanir — iki bagimsiz yuvarlamanin degil, ZATEN
        // yuvarlanmis iki tutarin farkidir. Boylece yevmiye kaydi KURUSUNA kadar dengeli cikar.
        var spreadIncome = fairValueAmount - convertedAmount;

        return new FxQuoteResult(customerRate, convertedAmount, spreadIncome);
    }

    /// <summary>
    /// TRY -&gt; yabanci para. <paramref name="amount"/> musterinin verdigi TRY tutaridir;
    /// <c>ConvertedAmount</c> musterinin aldigi yabanci tutardir (musteri kuruyla, referans
    /// kurdan az — yani musteri ayni TRY icin, komisyonsuz duruma gore DAHA AZ yabanci alir).
    /// <para>
    /// <c>CustomerRate</c> burada "1 yabanci = kac TRY" anlaminda ama musterinin ALEYHINE
    /// carpitilmistir (referans kurdan YUKSEK): <c>midRate / (1 - spread/100)</c>. Boylece
    /// "musteri kuru daima referans kurdan musterinin aleyhine sapar" ilkesi HER IKI yonde
    /// de dogru kalir — yabanci->TRY'de musteri kuru DUSUK (az TRY alir), TRY->yabanci'de
    /// musteri kuru YUKSEK (cok TRY vermis gibi az yabanci alir).
    /// </para>
    /// </summary>
    public static FxQuoteResult ForTryToForeign(decimal amount, decimal midRate, decimal spreadPercent)
    {
        var customerRate = midRate / (1 - spreadPercent / 100m);

        // TRY kasa bacaginin NET (komisyonsuz) tutari `amount`dan DOGRUDAN yuvarlanir —
        // ZINCIRLEME yuvarlama (round -> round) YOK. Boylece komisyon, ayni `amount`dan
        // tureyen iki BAGIMSIZ yuvarlanmis tutarin farkidir; TRY bacagi (kaynak) bu sayede
        // HER ZAMAN kurusuna kadar dengeli cikar (bkz. ForForeignToTry ile ayni ilke —
        // orada da her iki tutar dogrudan `amount`dan turer, birbirinden degil).
        var netTryAmount = decimal.Round(amount * (1 - spreadPercent / 100m), 2, MidpointRounding.AwayFromZero);
        var spreadIncome = amount - netTryAmount;

        // Musterinin fiilen aldigi yabanci tutar: NET TRY tutarinin referans kurdaki
        // karsiligi. Bu ayrica yuvarlanir ama YABANCI bacak (ForDeposit) iki posting'i de
        // AYNI tutari tasidigi icin (kasa borc = musteri alacak) bu deger ne olursa olsun
        // kendi icinde HER ZAMAN dengelidir — TRY bacaginin dengesi buna bagli DEGILDIR.
        var convertedAmount = decimal.Round(netTryAmount / midRate, 2, MidpointRounding.AwayFromZero);

        return new FxQuoteResult(customerRate, convertedAmount, spreadIncome);
    }
}

public sealed record FxQuoteResult(decimal CustomerRate, decimal ConvertedAmount, decimal SpreadIncome);
