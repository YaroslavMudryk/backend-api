using Microsoft.EntityFrameworkCore;
using ModeSync.Domain.Rates;
using ModeSync.Domain.Users;
using ModeSync.Infrastructure.Persistence;

namespace ModeSync.Api.Money;

/// <summary>Курси вибраного джерела за період: для дати береться останній курс не пізніше неї (до 10 днів назад).</summary>
public static class FxLookup
{
    public static async Task<Func<string, DateOnly, decimal?>> LoadAsync(
        ModeSyncDbContext db, FxSource source, FxRateSide side, IEnumerable<string> currencies, DateOnly from, DateOnly to, CancellationToken ct)
    {
        var codes = currencies.Where(c => c != ExchangeRate.Uah).Distinct().ToList();
        var since = from.AddDays(-10);
        var rates = codes.Count == 0 ? []
            : await db.ExchangeRates.AsNoTracking()
                .Where(r => codes.Contains(r.Currency) && r.Source == source && r.RateDate >= since && r.RateDate <= to).ToListAsync(ct);
        var byCurrency = rates.GroupBy(r => r.Currency).ToDictionary(g => g.Key, g => g.OrderByDescending(r => r.RateDate).ToList());
        return (currency, date) => byCurrency.TryGetValue(currency, out var list)
            && list.FirstOrDefault(r => r.RateDate <= date && r.RateDate > date.AddDays(-10)) is { } rate ? FxMath.Rate(rate, side) : null;
    }
}
