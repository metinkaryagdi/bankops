using BankOps.Modules.Ledger.Infrastructure.ReadModels;
using BankOps.Shared.Kernel.Results;
using Marten;
using MediatR;

namespace BankOps.Modules.Ledger.Application.Queries;

public sealed record FxRateListItem(
    string ForeignCurrency,
    decimal MidRate,
    decimal SpreadPercent,
    decimal CustomerRate,
    DateTimeOffset UpdatedAtUtc);

public sealed record ListFxRatesQuery : IRequest<Result<IReadOnlyList<FxRateListItem>>>;

/// <summary>Guncel doviz kuru tablosu — musteriye uygulanan kur (spread dahil) seffaflik icin ayrica gosterilir.</summary>
internal sealed class ListFxRatesQueryHandler(IQuerySession session)
    : IRequestHandler<ListFxRatesQuery, Result<IReadOnlyList<FxRateListItem>>>
{
    public async Task<Result<IReadOnlyList<FxRateListItem>>> Handle(
        ListFxRatesQuery request, CancellationToken cancellationToken)
    {
        var rates = await session.Query<ExchangeRate>()
            .OrderBy(r => r.ForeignCurrency)
            .ToListAsync(cancellationToken);

        var items = rates
            .Select(r => new FxRateListItem(
                r.ForeignCurrency, r.MidRate, r.SpreadPercent,
                r.MidRate * (1 - r.SpreadPercent / 100m), r.UpdatedAtUtc))
            .ToList();

        return Result.Success<IReadOnlyList<FxRateListItem>>(items);
    }
}
