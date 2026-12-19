using DiAvto.Application.Catalog;
using DiAvto.Application.Formatting;
using DiAvto.Domain;
using DiAvto.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace DiAvto.ManagerSite.Features.Listings;

/// <summary>
/// Приводит названия и характеристики автомобиля к русскому/латинскому виду.
/// Источник истины — справочники брендов и моделей, которые синхронизируются с che168.
/// </summary>
public sealed class ListingLocalizationContext
{
    public IReadOnlyDictionary<string, Brand> BrandsByName { get; init; } =
        new Dictionary<string, Brand>(StringComparer.Ordinal);

    public IReadOnlyDictionary<int, Brand> BrandsById { get; init; } =
        new Dictionary<int, Brand>();

    public IReadOnlyDictionary<string, CarSeries> SeriesByName { get; init; } =
        new Dictionary<string, CarSeries>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, CarSeries> SeriesByPinyin { get; init; } =
        new Dictionary<string, CarSeries>(StringComparer.OrdinalIgnoreCase);
}

public static class ListingLocalization
{
    public static async Task<ListingLocalizationContext> LoadAsync(
        DiAvtoDbContext db,
        CancellationToken cancellationToken = default)
    {
        var brands = await db.Brands
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        var series = await db.CarSeries
            .AsNoTracking()
            .Where(x => x.NameRu != null || x.Pinyin != null)
            .ToListAsync(cancellationToken);

        return new ListingLocalizationContext
        {
            BrandsByName = brands
                .GroupBy(x => x.Name, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal),
            BrandsById = brands
                .GroupBy(x => x.Id)
                .ToDictionary(x => x.Key, x => x.First()),
            SeriesByName = series
                .GroupBy(x => x.Name, StringComparer.Ordinal)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.Ordinal),
            SeriesByPinyin = series
                .Where(x => !string.IsNullOrWhiteSpace(x.Pinyin))
                .GroupBy(x => x.Pinyin!, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(x => x.Key, x => x.First(), StringComparer.OrdinalIgnoreCase)
        };
    }

    public static bool Apply(CarListing listing, ListingLocalizationContext context)
    {
        var changed = false;

        var brand = LocalizeBrand(listing.BrandName, context);
        if (!string.Equals(brand, listing.BrandName, StringComparison.Ordinal))
        {
            listing.BrandName = brand;
            changed = true;
        }

        var series = LocalizeSeries(listing.SeriesName, context);
        if (!string.Equals(series, listing.SeriesName, StringComparison.Ordinal))
        {
            listing.SeriesName = series;
            changed = true;
        }

        changed |= SetSpec(listing.CityName, LocalizeSpec(listing.CityName), value => listing.CityName = value);
        changed |= SetSpec(listing.Color, LocalizeSpec(listing.Color), value => listing.Color = value);
        changed |= SetSpec(listing.BodyType, LocalizeSpec(listing.BodyType), value => listing.BodyType = value);
        changed |= SetSpec(listing.FuelType, LocalizeSpec(listing.FuelType), value => listing.FuelType = value);
        changed |= SetSpec(listing.Gearbox, LocalizeSpec(listing.Gearbox), value => listing.Gearbox = value);
        changed |= SetSpec(listing.EmissionStandard, LocalizeSpec(listing.EmissionStandard), value => listing.EmissionStandard = value);

        return changed;
    }

    private static string? LocalizeBrand(string? value, ListingLocalizationContext context)
    {
        if (string.IsNullOrWhiteSpace(value) || !ContainsChinese(value))
        {
            return value;
        }

        var dictionary = BrandLocalization.GetRussianName(value);
        if (!string.IsNullOrWhiteSpace(dictionary))
        {
            return dictionary;
        }

        if (context.BrandsByName.TryGetValue(value.Trim(), out var brand))
        {
            return FirstNonEmpty(brand.NameRu, brand.NameLatin, StripChinese(value));
        }

        return StripChinese(value);
    }

    private static string? LocalizeSeries(string? value, ListingLocalizationContext context)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        if (!ContainsChinese(value))
        {
            if (context.SeriesByPinyin.TryGetValue(value.Trim(), out var pinyinSeries))
            {
                return ResolveSeriesName(pinyinSeries, context) ?? value;
            }

            return value;
        }

        var dictionary = ModelLocalization.GetName(value);
        if (!string.IsNullOrWhiteSpace(dictionary))
        {
            return dictionary;
        }

        if (context.SeriesByName.TryGetValue(value.Trim(), out var series))
        {
            var resolved = ResolveSeriesName(series, context);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                return resolved;
            }
        }

        var normalized = CarSpecTranslator.NormalizeSeriesSuffixes(value);
        var label = ContainsChinese(normalized) ? StripChinese(normalized) : normalized;
        label = CarSpecTranslator.CleanSeriesLabel(label);

        return CarSpecTranslator.IsMeaninglessSeriesLabel(label) ? null : label;
    }

    private static string? ResolveSeriesName(CarSeries series, ListingLocalizationContext context)
    {
        if (!string.IsNullOrWhiteSpace(series.NameRu))
        {
            var nameRu = CarSpecTranslator.NormalizeSeriesSuffixes(series.NameRu);
            if (!CarSpecTranslator.IsMeaninglessSeriesLabel(nameRu))
            {
                return nameRu;
            }
        }

        var name = series.Name;

        if (context.BrandsById.TryGetValue(series.BrandId, out var brand) &&
            !string.IsNullOrWhiteSpace(brand.Name) &&
            name.StartsWith(brand.Name, StringComparison.Ordinal))
        {
            var rest = name[brand.Name.Length..].Trim();
            var model = ModelLocalization.GetName(rest);
            if (!string.IsNullOrWhiteSpace(model))
            {
                return model;
            }

            var normalizedRest = CarSpecTranslator.NormalizeSeriesSuffixes(rest);
            if (!ContainsChinese(normalizedRest))
            {
                var cleaned = CarSpecTranslator.CleanSeriesLabel(normalizedRest);
                if (!CarSpecTranslator.IsMeaninglessSeriesLabel(cleaned))
                {
                    return cleaned;
                }
            }
        }

        var direct = ModelLocalization.GetName(name);
        if (!string.IsNullOrWhiteSpace(direct))
        {
            return direct;
        }

        return string.IsNullOrWhiteSpace(series.Pinyin) ? null : series.Pinyin;
    }

    private static string? LocalizeSpec(string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || !ContainsChinese(value))
        {
            return value;
        }

        var translated = CarSpecTranslator.Translate(value);
        if (string.IsNullOrWhiteSpace(translated))
        {
            return null;
        }

        return ContainsChinese(translated) ? StripChinese(translated) : translated;
    }

    private static bool SetSpec(string? current, string? next, Action<string?> set)
    {
        if (string.Equals(current, next, StringComparison.Ordinal))
        {
            return false;
        }

        set(next);
        return true;
    }

    private static string? StripChinese(string value)
    {
        var latin = new string(value.Where(ch => ch is < '\u4e00' or > '\u9fff').ToArray())
            .Trim(' ', '-', '/', '·', ',', '.');

        return string.IsNullOrWhiteSpace(latin) ? null : latin;
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        return values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x));
    }

    private static bool ContainsChinese(string value)
    {
        return value.Any(ch => ch is >= '\u4e00' and <= '\u9fff');
    }
}
