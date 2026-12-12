using BankOps.Modules.Ledger.Domain.Accounts;
using BankOps.Modules.Ledger.Domain.Events;
using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Kernel.Results;
using JasperFx.Events;
using Marten;
using MediatR;

namespace BankOps.Modules.Ledger.Application.Queries;

/// <summary>
/// EVENT SOURCING'IN VITRINI: hesabin bakiyesini sifirdan event'leri oynatarak yeniden hesaplar
/// ve okuma modeliyle (projeksiyon) karsilastirir.
/// <para>
/// Bu uc iki soruyu ayni anda cevaplar:
/// (1) Projeksiyon bozulursa fark eder miyiz? (2) Gecmisi gercekten yeniden kurabiliyor muyuz?
/// Demo/hata ayiklama amaclidir; uretimde yetkili rollere kisitlanmali.
/// </para>
/// </summary>
public sealed record ReplayAccountQuery(Guid AccountId) : IRequest<Result<AccountReplayReport>>;

public sealed record ReplayedEvent(
    long Version,
    string EventType,
    DateTimeOffset TimestampUtc,
    decimal? Amount,
    string Summary);

public sealed record AccountReplayReport(
    Guid AccountId,
    string AccountNumber,
    int EventCount,
    long StreamVersion,
    decimal ProjectedBalance,
    decimal ReplayedBalance,
    decimal ProjectedHeldAmount,
    decimal ReplayedHeldAmount,
    bool IsConsistent,
    string Verdict,
    IReadOnlyList<ReplayedEvent> Events);

internal sealed class ReplayAccountQueryHandler(IDocumentSession session)
    : IRequestHandler<ReplayAccountQuery, Result<AccountReplayReport>>
{
    public async Task<Result<AccountReplayReport>> Handle(
        ReplayAccountQuery request,
        CancellationToken cancellationToken)
    {
        var events = await session.Events.FetchStreamAsync(request.AccountId, token: cancellationToken);
        if (events.Count == 0)
        {
            return Result.Failure<AccountReplayReport>(Error.NotFound(
                "ledger.stream.not_found", "Bu hesap için event stream bulunamadı."));
        }

        // (1) Sifirdan yeniden insa — projeksiyona hic bakmadan.
        var replayed = await session.Events.AggregateStreamAsync<Account>(request.AccountId, token: cancellationToken);
        if (replayed is null)
        {
            return Result.Failure<AccountReplayReport>(Error.Unexpected(
                "ledger.replay.failed", "Aggregate event'lerden yeniden inşa edilemedi."));
        }

        // (2) Mevcut okuma modeli.
        var projected = await session.LoadAsync<AccountSummary>(request.AccountId, cancellationToken);
        if (projected is null)
        {
            return Result.Failure<AccountReplayReport>(Error.Conflict(
                "ledger.projection.missing",
                "Event stream var ama projeksiyon yok. Projeksiyonun yeniden inşa edilmesi gerekiyor."));
        }

        var balanceMatches = projected.Balance == replayed.Balance;
        var holdMatches = projected.HeldAmount == replayed.HeldAmount;
        var isConsistent = balanceMatches && holdMatches;

        var verdict = isConsistent
            ? "TUTARLI — projeksiyon bakiyesi event replay sonucuyla birebir aynı."
            : $"SAPMA — projeksiyon {projected.Balance:F2}/{projected.HeldAmount:F2}, " +
              $"replay {replayed.Balance:F2}/{replayed.HeldAmount:F2} (bakiye/bloke).";

        return Result.Success(new AccountReplayReport(
            request.AccountId,
            replayed.AccountNumber,
            events.Count,
            events[^1].Version,
            projected.Balance,
            replayed.Balance,
            projected.HeldAmount,
            replayed.HeldAmount,
            isConsistent,
            verdict,
            events.Select(Describe).ToList()));
    }

    private static ReplayedEvent Describe(IEvent e) => e.Data switch
    {
        AccountOpened x => new ReplayedEvent(e.Version, nameof(AccountOpened), e.Timestamp, null,
            $"Hesap açıldı: {x.AccountNumber} ({x.OwnerName}, {x.Currency})"),

        FundsDeposited x => new ReplayedEvent(e.Version, nameof(FundsDeposited), e.Timestamp, x.Amount,
            $"Para yatırıldı: +{x.Amount:F2} {x.Currency} — {x.Reference}"),

        FundsWithdrawn x => new ReplayedEvent(e.Version, nameof(FundsWithdrawn), e.Timestamp, x.Amount,
            $"Para çekildi: -{x.Amount:F2} {x.Currency} — {x.Reference}"),

        TransferInitiated x => new ReplayedEvent(e.Version, nameof(TransferInitiated), e.Timestamp, x.Amount,
            $"Transfer çıkışı: -{x.Amount:F2} {x.Currency} -> {x.ToAccountNumber}"),

        TransferCompleted x => new ReplayedEvent(e.Version, nameof(TransferCompleted), e.Timestamp, x.Amount,
            $"Transfer girişi: +{x.Amount:F2} {x.Currency} <- {x.FromAccountNumber}"),

        TransferHeldForApproval x => new ReplayedEvent(e.Version, nameof(TransferHeldForApproval), e.Timestamp, x.Amount,
            $"Onaya düştü, {x.Amount:F2} {x.Currency} bloke edildi -> {x.ToAccountNumber}"),

        TransferRejected x => new ReplayedEvent(e.Version, nameof(TransferRejected), e.Timestamp, x.Amount,
            $"Onay reddedildi, {x.Amount:F2} {x.Currency} bloke serbest: {x.Reason}"),

        InterestAccrued x => new ReplayedEvent(e.Version, nameof(InterestAccrued), e.Timestamp, x.Amount,
            $"Faiz tahakkuku: +{x.Amount:F2} {x.Currency} (%{x.AnnualRatePercent}, {x.ForBusinessDate:yyyy-MM-dd})"),

        ExternalCreditPosted x => new ReplayedEvent(e.Version, nameof(ExternalCreditPosted), e.Timestamp, x.Amount,
            $"Dış kaynaklı alacak: +{x.Amount:F2} {x.Currency} ({x.SourceModule}: {x.Reason})"),

        GeneralLedgerPosted x => new ReplayedEvent(e.Version, nameof(GeneralLedgerPosted), e.Timestamp, x.Amount,
            $"GL kaydı [{x.Side}]: {x.Amount:F2} {x.Currency} — {x.Reason}"),

        AccountFrozen x => new ReplayedEvent(e.Version, nameof(AccountFrozen), e.Timestamp, null,
            $"Hesap bloke edildi: {x.Reason}"),

        AccountUnfrozen x => new ReplayedEvent(e.Version, nameof(AccountUnfrozen), e.Timestamp, null,
            $"Bloke kaldırıldı: {x.Reason}"),

        AccountClosed x => new ReplayedEvent(e.Version, nameof(AccountClosed), e.Timestamp, null,
            $"Hesap kapatıldı: {x.Reason}"),

        // Ters kayit denetimde en kritik satirdir: hangi islemi duzelttigi acikca gorunmelidir.
        TransactionReversed x => new ReplayedEvent(e.Version, nameof(TransactionReversed), e.Timestamp, x.Amount,
            $"Ters kayıt: {(x.Side == PostingSide.Debit ? "-" : "+")}{x.Amount:F2} {x.Currency} " +
            $"— {x.OriginalTransactionId} işlemi düzeltildi ({x.Reason})"),

        _ => new ReplayedEvent(e.Version, e.EventTypeName, e.Timestamp, null, "Bilinmeyen event tipi.")
    };
}
