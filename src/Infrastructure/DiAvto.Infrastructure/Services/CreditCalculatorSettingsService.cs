using System.Globalization;
using DiAvto.Application.Public;
using DiAvto.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.Infrastructure.Services;

public sealed class CreditCalculatorSettingsService : ICreditCalculatorSettingsService
{
    private readonly DiAvtoDbContext _db;

    public CreditCalculatorSettingsService(DiAvtoDbContext db)
    {
        _db = db;
    }

    public async Task<CreditCalculatorSettings> GetAsync(CancellationToken cancellationToken = default)
    {
        var values = await _db.AppSettings
            .AsNoTracking()
            .Where(x => x.Key.StartsWith("CreditCalculator."))
            .ToDictionaryAsync(x => x.Key, x => x.Value, cancellationToken);

        var d = CreditCalculatorSettings.Default;

        decimal Decimal(string key, decimal fallback) =>
            values.TryGetValue(key, out var raw) &&
            decimal.TryParse(raw, NumberStyles.Number, CultureInfo.InvariantCulture, out var value)
                ? value
                : fallback;

        int Integer(string key, int fallback) =>
            values.TryGetValue(key, out var raw) &&
            int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? value
                : fallback;

        string Text(string key, string fallback) =>
            values.TryGetValue(key, out var raw) && !string.IsNullOrWhiteSpace(raw)
                ? raw
                : fallback;

        return new CreditCalculatorSettings(
            Decimal("CreditCalculator.AnnualRatePercent", d.AnnualRatePercent),
            Decimal("CreditCalculator.MinDownPaymentPercent", d.MinDownPaymentPercent),
            Decimal("CreditCalculator.MaxDownPaymentPercent", d.MaxDownPaymentPercent),
            Integer("CreditCalculator.MinTermMonths", d.MinTermMonths),
            Integer("CreditCalculator.MaxTermMonths", d.MaxTermMonths),
            Integer("CreditCalculator.DefaultTermMonths", d.DefaultTermMonths),
            Decimal("CreditCalculator.MinAmount", d.MinAmount),
            Decimal("CreditCalculator.MaxAmount", d.MaxAmount),
            Text("CreditCalculator.FormulaNote", d.FormulaNote));
    }
}
