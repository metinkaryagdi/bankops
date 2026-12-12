using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Contracts.Ledger;
using BankOps.Shared.Infrastructure.Web;
using BankOps.Shared.Kernel.Abstractions;
using BankOps.Shared.Kernel.Results;
using Marten;
using MediatR;

namespace BankOps.Modules.Ledger.Application.Queries;

public sealed record AccountListItem(
    Guid AccountId,
    string AccountNumber,
    string OwnerName,
    AccountKind Kind,
    string Currency,
    decimal Balance,
    decimal HeldAmount,
    decimal AvailableBalance,
    AccountStatus Status,
    Guid BranchId,
    string? GlCode,
    int MovementCount,
    DateTimeOffset LastActivityAtUtc);

public sealed record ListAccountsQuery(
    Guid? BranchId = null,
    string? Search = null,
    bool IncludeGeneralLedger = false,
    int Take = 100) : IRequest<Result<IReadOnlyList<AccountListItem>>>;

internal sealed class ListAccountsQueryHandler(IQuerySession session, ICurrentUser currentUser)
    : IRequestHandler<ListAccountsQuery, Result<IReadOnlyList<AccountListItem>>>
{
    public async Task<Result<IReadOnlyList<AccountListItem>>> Handle(
        ListAccountsQuery request,
        CancellationToken cancellationToken)
    {
        var query = session.Query<AccountSummary>().AsQueryable();

        // Gise ve kredi uzmani yalnizca kendi subesini gorur; merkezi roller hepsini.
        var branchFilter = currentUser.IsInRole(
            BankOpsRoles.Admin, BankOpsRoles.ComplianceOfficer, BankOpsRoles.BackOffice)
            ? request.BranchId
            : currentUser.BranchId ?? request.BranchId;

        if (branchFilter is not null) query = query.Where(a => a.BranchId == branchFilter);

        if (!request.IncludeGeneralLedger) query = query.Where(a => a.GlCode == null);

        if (!string.IsNullOrWhiteSpace(request.Search))
        {
            var term = request.Search.Trim();
            query = query.Where(a => a.AccountNumber.Contains(term) || a.OwnerName.Contains(term));
        }

        var accounts = await query
            .OrderBy(a => a.AccountNumber)
            .Take(Math.Clamp(request.Take, 1, 500))
            .ToListAsync(cancellationToken);

        var items = accounts.Select(Map).ToList();
        return Result.Success<IReadOnlyList<AccountListItem>>(items);
    }

    internal static AccountListItem Map(AccountSummary a) => new(
        a.Id, a.AccountNumber, a.OwnerName, a.Kind, a.Currency, a.Balance, a.HeldAmount,
        a.AvailableBalance, a.Status, a.BranchId, a.GlCode, a.MovementCount, a.LastActivityAtUtc);
}

public sealed record GetAccountQuery(Guid AccountId) : IRequest<Result<AccountListItem>>;

internal sealed class GetAccountQueryHandler(IQuerySession session)
    : IRequestHandler<GetAccountQuery, Result<AccountListItem>>
{
    public async Task<Result<AccountListItem>> Handle(GetAccountQuery request, CancellationToken cancellationToken)
    {
        var summary = await session.LoadAsync<AccountSummary>(request.AccountId, cancellationToken);

        return summary is null
            ? Result.Failure<AccountListItem>(Error.NotFound("ledger.account.not_found", "Hesap bulunamadı."))
            : Result.Success(ListAccountsQueryHandler.Map(summary));
    }
}

public sealed record StatementLine(
    Guid TransactionId,
    DateTimeOffset OccurredAtUtc,
    MovementType MovementType,
    MovementDirection Direction,
    decimal Amount,
    decimal BalanceImpact,
    decimal RunningBalance,
    string Currency,
    string? CounterpartyDescriptor,
    string Reference);

public sealed record AccountStatement(
    Guid AccountId,
    string AccountNumber,
    string OwnerName,
    string Currency,
    decimal ClosingBalance,
    IReadOnlyList<StatementLine> Lines,
    string? NextCursor)
{
    public bool HasMore => NextCursor is not null;
}

public sealed record GetAccountStatementQuery(Guid AccountId, int Take = 100, string? Cursor = null)
    : IRequest<Result<AccountStatement>>;

/// <summary>
/// Hesap ekstresi — keyset (cursor) sayfalamali.
/// <para>
/// <b>Onceki hali butun hareket gecmisini BELLEGE YUKLUYORDU</b> (sonra ilk 100 satiri
/// donmek icin). Bin hareketli bir hesapta bu, her ekstre acilisinda bin satir okumak
/// demekti ve maliyet hesap yaslandikca buyuyordu. Simdi yalnizca sayfanin kendisi okunur.
/// </para>
/// <para>
/// <b>KARAR NOTU — yuruyen bakiye nasil hesaplanir?</b> Yuruyen bakiye tanimi geregi
/// "bastan buraya kadarki toplam"dir; sayfayi sifirdan baslamadan uretebilmek icin bir
/// CIPA gerekir. Cipa olarak <see cref="AccountSummary.Balance"/> (kapanis bakiyesi)
/// kullanilir ve sayfa geriye dogru yurutulur:
/// <c>sayfanin en yeni satirindaki bakiye = kapanis - (o satirdan SONRAKI etkilerin toplami)</c>.
/// Sonraki etkilerin toplami tek bir <c>SUM</c> sorgusudur, satirlar okunmaz.
/// </para>
/// <para>
/// Bunun bir yan faydasi var: ekstrenin ust satiri artik ekranin basindaki kapanis bakiyesiyle
/// <b>her zaman ayni</b>. Eskiden sifirdan toplandigi icin projeksiyon ile hareketler arasinda
/// bir sapma olsaydi iki sayi sessizce farkli cikardi. Sapmanin kendisi zaten gun sonu
/// mutabakatinin isidir (<c>replay</c> ile karsilastirma) — ekstre onu gizlemez, sadece
/// tutarli bir hikaye anlatir.
/// </para>
/// <para>
/// <b>KARAR NOTU — bu cipa <see cref="LedgerTransaction"/> ASYNC projeksiyona geçseydi
/// dogru olmazdi.</b> Bu tam olarak denendi (bkz. README "Bilinen sınırlar ve karar
/// notları") ve Marten'in async daemon'unun bu uygulamanin idempotency deseninde kalici
/// olarak takilabildigi gozlemlenince GERI ALINDI; <c>LedgerTransaction</c> bilincli olarak
/// Inline KALIR. Biri bu cipayi tekrar <c>LedgerTransaction</c>'in kendi toplamina tasimaya
/// kalkarsa, once o karar notunu okusun.
/// </para>
/// </summary>
internal sealed class GetAccountStatementQueryHandler(IQuerySession session)
    : IRequestHandler<GetAccountStatementQuery, Result<AccountStatement>>
{
    public async Task<Result<AccountStatement>> Handle(
        GetAccountStatementQuery request,
        CancellationToken cancellationToken)
    {
        var summary = await session.LoadAsync<AccountSummary>(request.AccountId, cancellationToken);
        if (summary is null)
            return Result.Failure<AccountStatement>(Error.NotFound("ledger.account.not_found", "Hesap bulunamadı."));

        var query = session.Query<LedgerTransaction>().Where(t => t.AccountId == request.AccountId);

        if (request.Cursor is not null)
        {
            if (!KeysetCursor.TryDecodeLong(request.Cursor, out var beforeVersion))
                return Result.Failure<AccountStatement>(KeysetCursor.InvalidCursor);

            query = query.Where(t => t.StreamVersion < beforeVersion);
        }

        var take = Math.Clamp(request.Take, 1, 500);

        // Bir fazla cek: "daha var mi" sorusunu ayri bir COUNT olmadan cevaplar.
        var fetched = await query
            .OrderByDescending(t => t.StreamVersion)
            .Take(take + 1)
            .ToListAsync(cancellationToken);

        var hasMore = fetched.Count > take;
        var movements = hasMore ? fetched.Take(take).ToList() : fetched.ToList();

        if (movements.Count == 0)
        {
            return Result.Success(new AccountStatement(
                summary.Id, summary.AccountNumber, summary.OwnerName, summary.Currency, summary.Balance,
                [], NextCursor: null));
        }

        // Sayfanin en yeni satirindan SONRAKI hareketlerin toplam etkisi (satirlar okunmadan).
        var newestVersion = movements[0].StreamVersion;

        var impactAfterPage = await session.Query<LedgerTransaction>()
            .Where(t => t.AccountId == request.AccountId && t.StreamVersion > newestVersion)
            .SumAsync(t => t.BalanceImpact, cancellationToken);

        var running = summary.Balance - impactAfterPage;
        var lines = new List<StatementLine>(movements.Count);

        foreach (var movement in movements)
        {
            lines.Add(new StatementLine(
                movement.TransactionId,
                movement.OccurredAtUtc,
                movement.MovementType,
                movement.Direction,
                movement.Amount,
                movement.BalanceImpact,
                running,
                movement.Currency,
                movement.CounterpartyDescriptor,
                movement.Reference));

            // Bir alt (daha eski) satirdaki bakiye, bu satirin etkisi ALINMADAN oncekidir.
            running -= movement.BalanceImpact;
        }

        return Result.Success(new AccountStatement(
            summary.Id, summary.AccountNumber, summary.OwnerName, summary.Currency, summary.Balance,
            lines,
            hasMore ? KeysetCursor.EncodeLong(movements[^1].StreamVersion) : null));
    }
}
