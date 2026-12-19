using DiAvto.Application.Pricing;

namespace DiAvto.Application.Search;

/// <summary>
/// Валюта источника: Китай — юань, Япония — иена, Корея — вона.
/// Цена автомобиля в БД и в выдаче площадки хранится в валюте источника.
/// </summary>
public static class SourceCurrencies
{
    public static string ForSourceKey(string? sourceKey)
    {
        return (sourceKey ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "autolife" => "JPY",
            "encar" => "KRW",
            _ => "CNY"
        };
    }

    public static PriceCurrency ToPriceCurrency(string currency)
    {
        return (currency ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "RUB" => PriceCurrency.Rub,
            "JPY" => PriceCurrency.Jpy,
            "KRW" => PriceCurrency.Krw,
            _ => PriceCurrency.Cny
        };
    }

    public static string ToCurrencyCode(PriceCurrency currency)
    {
        return currency switch
        {
            PriceCurrency.Rub => "RUB",
            PriceCurrency.Jpy => "JPY",
            PriceCurrency.Krw => "KRW",
            _ => "CNY"
        };
    }

    public static string LocalCurrency(PriceCurrency currency)
    {
        return currency == PriceCurrency.Rub ? "CNY" : ToCurrencyCode(currency);
    }

    public static string LocalCurrencyOf(PriceCurrency currency, string fallbackCurrency)
    {
        return currency == PriceCurrency.Rub ? fallbackCurrency : ToCurrencyCode(currency);
    }

    public static decimal RateFor(ImportCurrencyRates rates, string currency)
    {
        return rates.RateFor(currency);
    }

    /// <summary>Страна импорта для сводной таблицы по ключу источника.</summary>
    public static string CountryForSourceKey(string? sourceKey)
    {
        return (sourceKey ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "encar" => "Корея",
            "autolife" => "Япония",
            "che168" or "dongchedi" => "Китай",
            _ => "Не указано"
        };
    }

    public static string NameRu(string currency)
    {
        return (currency ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "JPY" => "иена",
            "KRW" => "вона",
            "RUB" => "рубль",
            _ => "юань"
        };
    }

    public static string NameRuPluralLocative(string currency)
    {
        return (currency ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "JPY" => "иенах",
            "KRW" => "вонах",
            "RUB" => "рублях",
            _ => "юанях"
        };
    }

    public static string PairTitle(string currency, string quoteCurrency = "RUB")
    {
        var left = (currency ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "JPY" => "Иена",
            "KRW" => "Вона",
            "RUB" => "Рубль",
            _ => "Юань"
        };
        var right = quoteCurrency == "RUB" ? "Рубль" : quoteCurrency;
        return $"{left} / {right}";
    }

    public static string Symbol(string currency)
    {
        return (currency ?? string.Empty).Trim().ToUpperInvariant() switch
        {
            "JPY" => "¥",
            "KRW" => "₩",
            "RUB" => "₽",
            _ => "¥"
        };
    }
}
