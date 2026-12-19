using DiAvto.Domain;

namespace DiAvto.Application.Catalog;

/// <summary>Данные одного найденного автомобиля для сводной таблицы.</summary>
public sealed record CatalogListingSnapshot
{
    public string Brand { get; init; } = string.Empty;
    public string Model { get; init; } = string.Empty;
    public string? CountryImport { get; init; } = "Китай";
    public string? CountryBrand { get; init; }
    public int? Year { get; init; }
    public int? MileageKm { get; init; }
    public string? BodyType { get; init; }
    public string? Drive { get; init; }
    public string? Engine { get; init; }
    public string? Gearbox { get; init; }
    public string? Power { get; init; }

    /// <summary>Актуальная цена в рублях по курсу поиска.</summary>
    public decimal PriceRub { get; init; }

    public string? Url { get; init; }
}

/// <summary>Готовая строка сводного каталога до сохранения в БД.</summary>
public sealed record CatalogGroupDraft(
    string GroupKey,
    string CountryBrand,
    string CountryImport,
    string Brand,
    string Model,
    string BodyType,
    string Drive,
    string Engine,
    string Gearbox,
    string Power,
    int? Age,
    int? Year,
    decimal? PriceFrom,
    string? Note,
    string? ModelUrl,
    string Mileage);

/// <summary>
/// Объединяет предложения в строки по правилам листа «Сводный каталог»:
/// страна импорта + марка + базовая модель + год + группа пробега.
/// </summary>
public static class CatalogGroupBuilder
{
    public static IReadOnlyList<CatalogGroupDraft> Build(
        IEnumerable<CatalogListingSnapshot> listings,
        int? currentYear = null,
        string sourceLabel = "свежего поиска",
        string? noPriceNote = null)
    {
        var ageYear = currentYear ?? DateTime.UtcNow.Year;
        var groups = listings
            .Where(x => !string.IsNullOrWhiteSpace(x.Brand) && !string.IsNullOrWhiteSpace(x.Model))
            .GroupBy(x =>
            {
                var mileage = CatalogTableRules.ResolveMileageBand(x.MileageKm);
                return CatalogTableRules.BuildGroupKey(
                    x.CountryImport,
                    x.Brand,
                    x.Model,
                    x.Year,
                    mileage);
            })
            .ToList();

        var result = new List<CatalogGroupDraft>(groups.Count);

        foreach (var group in groups)
        {
            var items = group.ToList();
            var first = items[0];
            var priced = items.Where(x => x.PriceRub > 0).ToList();
            var average = priced.Count == 0
                ? (decimal?)null
                : decimal.Round(priced.Average(x => x.PriceRub), 0, MidpointRounding.AwayFromZero);

            var brand = CatalogTableRules.NormalizeBrand(first.Brand);
            var model = CatalogTableRules.NormalizeModel(first.Model);
            var mileage = CatalogTableRules.ResolveMileageBand(first.MileageKm);
            var countryImport = CatalogTableRules.NormalizeCountry(first.CountryImport);
            var countryBrand = FirstNonEmpty(
                CatalogTableRules.ResolveCountryBrand(brand),
                first.CountryBrand,
                CatalogPlaceholders.NotSpecified);

            var url = items
                .Select(x => x.Url)
                .FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));

            var note = priced.Count == 0
                ? noPriceNote ?? "Нет свежей цены для данной группы. Цена не рассчитана."
                : $"Средняя актуальная цена: {priced.Count} из {items.Count} предложений. " +
                  $"Модель/год добавлены из {sourceLabel}.";

            result.Add(new CatalogGroupDraft(
                group.Key,
                countryBrand,
                countryImport,
                brand,
                model,
                CatalogTableRules.JoinDistinct(items.Select(x => x.BodyType), CatalogPlaceholders.NotSpecified),
                CatalogTableRules.JoinDistinct(items.Select(x => x.Drive), CatalogPlaceholders.NotSpecified),
                CatalogTableRules.JoinDistinct(items.Select(x => x.Engine), CatalogPlaceholders.NotSpecified),
                CatalogTableRules.JoinDistinct(items.Select(x => x.Gearbox), CatalogPlaceholders.NotSpecified),
                CatalogTableRules.JoinDistinct(items.Select(x => x.Power), CatalogPlaceholders.NotSpecified),
                CatalogTableRules.ResolveAge(first.Year, ageYear),
                first.Year,
                average,
                note,
                url,
                mileage));
        }

        return result
            .OrderBy(x => x.CountryImport, StringComparer.Ordinal)
            .ThenBy(x => x.Brand, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Model, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.Year)
            .ToList();
    }

    private static string FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x)) ?? string.Empty;
    }
}
