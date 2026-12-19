using System.Text;

namespace DiAvto.Application.Formatting;

/// <summary>
/// Человекочитаемая ссылка на карточку клиента:
/// /card/{марка}/{модель}/{код}. Старый короткий адрес /card/{код} продолжает работать.
/// </summary>
public static class ClientCardUrlBuilder
{
    public static string Build(
        string? baseUrl,
        string? publicId,
        string? brandName,
        string? seriesName)
    {
        var root = string.IsNullOrWhiteSpace(baseUrl)
            ? "https://diautogo.ru"
            : baseUrl.TrimEnd('/');

        return root + BuildPath(publicId, brandName, seriesName);
    }

    public static string BuildPath(string? publicId, string? brandName, string? seriesName)
    {
        var brand = Slugify(CarSpecTranslator.TranslateBrand(brandName));
        var series = Slugify(CarSpecTranslator.TranslateSeries(seriesName));

        if (string.IsNullOrWhiteSpace(brand))
        {
            brand = "brand";
        }

        if (string.IsNullOrWhiteSpace(series))
        {
            series = "model";
        }

        return $"/card/{brand}/{series}/{publicId}";
    }

    public static string Slugify(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "";
        }

        var builder = new StringBuilder(value.Length + 8);
        var lastWasSeparator = true;

        foreach (var source in value.Trim())
        {
            var character = char.ToLowerInvariant(source);

            if (character is >= 'a' and <= 'z' or >= '0' and <= '9')
            {
                builder.Append(character);
                lastWasSeparator = false;
                continue;
            }

            if (TryTransliterate(character, out var latin))
            {
                foreach (var letter in latin)
                {
                    if (letter is >= 'a' and <= 'z' or >= '0' and <= '9')
                    {
                        builder.Append(letter);
                        lastWasSeparator = false;
                    }
                }

                continue;
            }

            if (!lastWasSeparator && builder.Length > 0)
            {
                builder.Append('-');
                lastWasSeparator = true;
            }
        }

        return builder.ToString().Trim('-');
    }

    private static bool TryTransliterate(char character, out string latin)
    {
        latin = character switch
        {
            'а' => "a",
            'б' => "b",
            'в' => "v",
            'г' => "g",
            'д' => "d",
            'е' => "e",
            'ё' => "e",
            'ж' => "zh",
            'з' => "z",
            'и' => "i",
            'й' => "y",
            'к' => "k",
            'л' => "l",
            'м' => "m",
            'н' => "n",
            'о' => "o",
            'п' => "p",
            'р' => "r",
            'с' => "s",
            'т' => "t",
            'у' => "u",
            'ф' => "f",
            'х' => "kh",
            'ц' => "ts",
            'ч' => "ch",
            'ш' => "sh",
            'щ' => "sch",
            'ъ' => "",
            'ы' => "y",
            'ь' => "",
            'э' => "e",
            'ю' => "yu",
            'я' => "ya",
            _ => ""
        };

        return latin.Length > 0;
    }
}
