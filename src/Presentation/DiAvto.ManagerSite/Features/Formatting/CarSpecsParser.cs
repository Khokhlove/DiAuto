using System.Globalization;
using System.Text.RegularExpressions;

namespace DiAvto.ManagerSite.Features.Formatting;

/// <summary>Извлекает из китайских строк объём, мощность и тип топлива.</summary>
public static partial class CarSpecsParser
{
    public static int ParseEngineCc(string? displacement)
    {
        if (string.IsNullOrWhiteSpace(displacement))
        {
            return 2000;
        }

        var match = NumberRegex().Match(displacement);
        if (!match.Success ||
            !decimal.TryParse(match.Value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var value))
        {
            return 2000;
        }

        return value < 20m
            ? (int)Math.Round(value * 1000m, MidpointRounding.AwayFromZero)
            : (int)Math.Round(value, MidpointRounding.AwayFromZero);
    }

    public static int ParsePowerHp(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        var match = PowerRegex().Match(text);
        return match.Success && int.TryParse(match.Groups[1].Value, out var hp)
            ? hp
            : 0;
    }

    public static (bool IsDiesel, bool IsElectric) DetectFuel(string? fuelType, bool isNewEnergy)
    {
        if (string.IsNullOrWhiteSpace(fuelType))
        {
            return (false, false);
        }

        var diesel = fuelType.Contains("柴油", StringComparison.Ordinal) ||
                     fuelType.Contains("Дизель", StringComparison.OrdinalIgnoreCase);
        var electric = fuelType.Contains("电动", StringComparison.Ordinal) ||
                       fuelType.Contains("纯电", StringComparison.Ordinal) ||
                       fuelType.Contains("Электро", StringComparison.OrdinalIgnoreCase);
        return (diesel, electric);
    }

    /// <summary>Есть ли в названии/комплектации признаки турбодвигателя.</summary>
    public static bool IsTurbo(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return text.Contains("TSI", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("TFSI", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("TDI", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("Turbo", StringComparison.OrdinalIgnoreCase) ||
               text.Contains("涡轮", StringComparison.Ordinal) ||
               TurboEngineRegex().IsMatch(text);
    }

    /// <summary>
    /// Оценочная мощность, если che168 не отдал точные параметры.
    /// Нужна для старых карточек, у которых нет блока характеристик.
    /// </summary>
    public static int? EstimatePowerHp(
        string? title,
        string? displacement,
        string? fuelType,
        int? year)
    {
        if (string.IsNullOrWhiteSpace(displacement))
        {
            return null;
        }

        var cc = ParseEngineCc(displacement);
        if (cc <= 0)
        {
            return null;
        }

        var text = title ?? "";
        var liters = cc / 1000m;
        var (diesel, electric) = DetectFuel(fuelType, false);

        if (electric)
        {
            return 150;
        }

        if (text.Contains("AMG ONE", StringComparison.OrdinalIgnoreCase))
        {
            return 1063;
        }

        if (text.Contains("G 650", StringComparison.OrdinalIgnoreCase))
        {
            return 630;
        }

        if (text.Contains("320i", StringComparison.OrdinalIgnoreCase))
        {
            return year is >= 2012 ? 184 : 156;
        }

        if (text.Contains("325i", StringComparison.OrdinalIgnoreCase))
        {
            return year is >= 2012 ? 218 : 184;
        }

        if (text.Contains("328i", StringComparison.OrdinalIgnoreCase))
        {
            return 245;
        }

        if (text.Contains("330i", StringComparison.OrdinalIgnoreCase))
        {
            return year is >= 2019 ? 258 : 252;
        }

        if (text.Contains("318i", StringComparison.OrdinalIgnoreCase))
        {
            return 136;
        }

        if (text.Contains("335i", StringComparison.OrdinalIgnoreCase))
        {
            return 306;
        }

        if (text.Contains("XR-V", StringComparison.OrdinalIgnoreCase))
        {
            if (liters >= 1.8m)
            {
                return 136;
            }

            return year is >= 2023 ? 124 : 131;
        }

        if (text.Contains("CR-V", StringComparison.OrdinalIgnoreCase))
        {
            if (liters >= 2.3m)
            {
                return year is <= 2011 ? 166 : 186;
            }

            return text.Contains('T') ? 193 : 155;
        }

        if (text.Contains("Accord", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("雅阁", StringComparison.Ordinal))
        {
            return liters >= 2.3m ? 186 : text.Contains('T') ? 194 : 155;
        }

        if (text.Contains("Vezel", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("缤智", StringComparison.Ordinal))
        {
            return text.Contains('T') ? 177 : 131;
        }

        if (text.Contains("CX-5", StringComparison.OrdinalIgnoreCase))
        {
            return liters >= 2.3m ? 192 : 155;
        }

        if (text.Contains("Levin", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("雷凌", StringComparison.Ordinal))
        {
            return text.Contains("1.8", StringComparison.Ordinal) ? 122 : 116;
        }

        if (text.Contains("Land Cruiser", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("兰德酷路泽", StringComparison.Ordinal))
        {
            return 381;
        }

        if (text.Contains("Focus", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("福克斯", StringComparison.Ordinal))
        {
            return liters >= 2m ? 170 : text.Contains('T') ? 181 : 125;
        }

        if (text.Contains("V40", StringComparison.OrdinalIgnoreCase))
        {
            return 190;
        }

        if (text.Contains("Lavida", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("朗逸", StringComparison.Ordinal))
        {
            return text.Contains('T') ? 150 : 113;
        }

        if (text.Contains("VS7", StringComparison.OrdinalIgnoreCase))
        {
            return 150;
        }

        if (text.Contains("B 200", StringComparison.OrdinalIgnoreCase) ||
            text.Contains("B200", StringComparison.OrdinalIgnoreCase))
        {
            return year is <= 2011 ? 136 : year is <= 2018 ? 156 : 193;
        }

        var turbo = text.Contains("TSI", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("TFSI", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("TDI", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("Turbo", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("涡轮", StringComparison.Ordinal) ||
                    TurboEngineRegex().IsMatch(text);

        var hpPerLiter = diesel ? 60m : turbo ? 100m : 70m;
        var estimate = (int)Math.Round(liters * hpPerLiter / 5m, MidpointRounding.AwayFromZero) * 5;

        return estimate > 0 ? estimate : null;
    }

    [GeneratedRegex(@"\d+(?:[.,]\d+)?", RegexOptions.CultureInvariant)]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"(\d{2,4})\s*(?:马力|匹|hp|HP|ps|PS)", RegexOptions.CultureInvariant)]
    private static partial Regex PowerRegex();

    [GeneratedRegex(@"(?<![A-Za-z])\d(?:\.\d)?\s*T(?![A-Za-z])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TurboEngineRegex();
}

