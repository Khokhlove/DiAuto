using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DiAvto.Domain;

namespace DiAvto.Application.Catalog;

/// <summary>
/// Правила сводного каталога: сопоставление строк, группы пробега и подписи.
/// Выделены отдельно, чтобы импорт Excel и результаты поиска считали одинаково.
/// </summary>
public static partial class CatalogTableRules
{
    public const int DefaultAgeYear = 2026;

    private static readonly Dictionary<string, string> BrandSpellings = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Hyuindai"] = "Hyundai",
        ["Gelly"] = "Geely",
        ["Cherry"] = "Chery",
        ["Dayhatsu"] = "Daihatsu"
    };

    private static readonly Dictionary<string, string> BrandCountries = new(StringComparer.OrdinalIgnoreCase)
    {
        // Китай
        ["212"] = "Китай",
        ["BAIC"] = "Китай",
        ["Baojun"] = "Китай",
        ["BYD"] = "Китай",
        ["Changan"] = "Китай",
        ["Chery"] = "Китай",
        ["Dongfeng"] = "Китай",
        ["EXEED"] = "Китай",
        ["FAW"] = "Китай",
        ["GAC"] = "Китай",
        ["Geely"] = "Китай",
        ["Great Wall"] = "Китай",
        ["Haval"] = "Китай",
        ["Hongqi"] = "Китай",
        ["iCAR"] = "Китай",
        ["JAC"] = "Китай",
        ["Jaecoo"] = "Китай",
        ["Jetour"] = "Китай",
        ["Jetta"] = "Китай",
        ["Leapmotor"] = "Китай",
        ["Li"] = "Китай",
        ["Lynk & Co"] = "Китай",
        ["Maxus"] = "Китай",
        ["MG"] = "Китай",
        ["Nio"] = "Китай",
        ["Omoda"] = "Китай",
        ["Roewe"] = "Китай",
        ["Seres"] = "Китай",
        ["Tank"] = "Китай",
        ["Wey"] = "Китай",
        ["Wuling"] = "Китай",
        ["Xpeng"] = "Китай",
        ["Zeekr"] = "Китай",
        ["Аурус"] = "Россия",
        ["Aurus"] = "Россия",
        ["Lada"] = "Россия",
        ["ВАЗ"] = "Россия",

        // Япония
        ["Acura"] = "Япония",
        ["Daihatsu"] = "Япония",
        ["Honda"] = "Япония",
        ["Infiniti"] = "Япония",
        ["Isuzu"] = "Япония",
        ["Lexus"] = "Япония",
        ["Mazda"] = "Япония",
        ["Mitsubishi"] = "Япония",
        ["Nissan"] = "Япония",
        ["Subaru"] = "Япония",
        ["Suzuki"] = "Япония",
        ["Toyota"] = "Япония",

        // Корея
        ["Daewoo"] = "Корея",
        ["Genesis"] = "Корея",
        ["Hyundai"] = "Корея",
        ["Kia"] = "Корея",
        ["Renault Samsung"] = "Корея",
        ["SsangYong"] = "Корея",

        // Германия
        ["Audi"] = "Германия",
        ["BMW"] = "Германия",
        ["Maybach"] = "Германия",
        ["Mercedes-Benz"] = "Германия",
        ["Opel"] = "Германия",
        ["Porsche"] = "Германия",
        ["Smart"] = "Германия",
        ["Volkswagen"] = "Германия",

        // США
        ["Buick"] = "США",
        ["Cadillac"] = "США",
        ["Chevrolet"] = "США",
        ["Chrysler"] = "США",
        ["Dodge"] = "США",
        ["Ford"] = "США",
        ["GMC"] = "США",
        ["Hummer"] = "США",
        ["Jeep"] = "США",
        ["Lincoln"] = "США",
        ["Tesla"] = "США",

        // Европа
        ["Alfa Romeo"] = "Италия",
        ["Ferrari"] = "Италия",
        ["Fiat"] = "Италия",
        ["Lamborghini"] = "Италия",
        ["Maserati"] = "Италия",
        ["Peugeot"] = "Франция",
        ["Renault"] = "Франция",
        ["Citroen"] = "Франция",
        ["DS"] = "Франция",
        ["Skoda"] = "Чехия",
        ["Volvo"] = "Швеция",
        ["Saab"] = "Швеция",
        ["Land Rover"] = "Великобритания",
        ["Jaguar"] = "Великобритания",
        ["MINI"] = "Великобритания",
        ["Bentley"] = "Великобритания",
        ["Rolls-Royce"] = "Великобритания",
        ["Aston Martin"] = "Великобритания",
        ["Lotus"] = "Великобритания"
    };

    public static string NormalizeCountry(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? CatalogPlaceholders.NotSpecified
            : CollapseSpaces(value);
    }

    public static string NormalizeBrand(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var brand = CollapseSpaces(value);
        if (BrandSpellings.TryGetValue(brand, out var corrected))
        {
            brand = corrected;
        }

        return brand;
    }

    public static string NormalizeModel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var model = RestylingSuffixRegex().Replace(value, " ");
        model = model.Replace('С', 'C').Replace('с', 'c').Replace('Х', 'X').Replace('х', 'x');
        return Regex.Replace(CollapseSpaces(model), @"\s+", " ").Trim(' ', '-', '/', '.', ',');
    }

    /// <summary>
    /// Ключ сопоставления: страна импорта + нормализованная марка + базовая модель + год + группа пробега.
    /// </summary>
    public static string BuildGroupKey(
        string? countryImport,
        string? brand,
        string? model,
        int? year,
        string? mileage)
    {
        var builder = new StringBuilder();
        builder.Append(NormalizeCountry(countryImport).ToUpperInvariant()).Append('|');
        builder.Append(NormalizeBrand(brand).ToUpperInvariant()).Append('|');
        builder.Append(NormalizeModel(model).ToUpperInvariant()).Append('|');
        builder.Append(year?.ToString(CultureInfo.InvariantCulture) ?? string.Empty).Append('|');
        builder.Append(NormalizeMileage(mileage).ToUpperInvariant());
        return builder.ToString();
    }

    public static string NormalizeMileage(string? value)
    {
        return string.IsNullOrWhiteSpace(value)
            ? CatalogPlaceholders.UnknownMileage
            : CollapseSpaces(value);
    }

    /// <summary>Возвращает подпись группы пробега по правилам таблицы.</summary>
    public static string ResolveMileageBand(int? mileageKm)
    {
        if (mileageKm is null or < 0)
        {
            return CatalogPlaceholders.UnknownMileage;
        }

        return mileageKm.Value switch
        {
            <= 50_000 => "до 50 тыс. км",
            <= 100_000 => "свыше 50 до 100 тыс. км",
            <= 150_000 => "свыше 100 до 150 тыс. км",
            _ => "свыше 150 тыс. км"
        };
    }

    /// <summary>Условный возраст: текущий год минус год выпуска.</summary>
    public static int? ResolveAge(int? year, int currentYear = DefaultAgeYear)
    {
        if (year is null or <= 0 || year > currentYear)
        {
            return null;
        }

        return currentYear - year.Value;
    }

    public static string? ResolveCountryBrand(string? brand)
    {
        if (string.IsNullOrWhiteSpace(brand))
        {
            return null;
        }

        return BrandCountries.GetValueOrDefault(brand.Trim());
    }

    /// <summary>
    /// Добавляет прежнюю цену в «Старая цена», сохраняя уникальные суммы через «/».
    /// </summary>
    public static string? MergeOldPrice(string? existingOldPrice, decimal? previousPrice)
    {
        var values = new List<string>();

        if (!string.IsNullOrWhiteSpace(existingOldPrice))
        {
            values.AddRange(existingOldPrice
                .Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Where(x => x.Length > 0));
        }

        if (previousPrice is > 0)
        {
            values.Add(FormatPrice(previousPrice.Value));
        }

        var unique = values
            .Distinct(StringComparer.Ordinal)
            .ToList();

        return unique.Count == 0 ? null : string.Join(" / ", unique);
    }

    public static string FormatPrice(decimal price)
    {
        return decimal.Round(price, 0, MidpointRounding.AwayFromZero)
            .ToString("0", CultureInfo.InvariantCulture);
    }

    public static string JoinDistinct(IEnumerable<string?> values, string fallback)
    {
        var unique = values
            .Select(x => x?.Trim())
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return unique.Count == 0 ? fallback : string.Join(" / ", unique);
    }

    private static string CollapseSpaces(string value)
    {
        return Regex.Replace(value.Trim(), @"\s+", " ");
    }

    [GeneratedRegex(@"\s*РЕСТАЙЛИНГ\s*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex RestylingSuffixRegex();
}
