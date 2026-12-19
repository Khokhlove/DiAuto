namespace DiAvto.Application.Pricing;

public readonly record struct ClientCardTotals(decimal CarPriceRub, decimal TotalRub);

/// <summary>Общие формулы пересчёта валют и стоимости автомобиля под ключ.</summary>
public static class PricingCalculator
{
    /// <summary>Курс валюты источника с наценкой: сколько рублей стоит одна единица валюты для клиента.</summary>
    public static decimal EffectiveRate(decimal exchangeRate, decimal markupPercent)
    {
        return decimal.Round(
            exchangeRate * (1m + markupPercent / 100m),
            4,
            MidpointRounding.AwayFromZero);
    }

    /// <summary>Пересчёт цены в рублях по курсу валюты источника (CNY, JPY, KRW) и наценке.</summary>
    public static decimal ToRub(decimal priceLocal, decimal exchangeRate, decimal markupPercent)
    {
        return decimal.Round(
            priceLocal * exchangeRate * (1m + markupPercent / 100m),
            2,
            MidpointRounding.AwayFromZero);
    }

    public static decimal CnyToRub(decimal priceCny, decimal exchangeRate, decimal markupPercent)
    {
        return ToRub(priceCny, exchangeRate, markupPercent);
    }

    /// <summary>Переводит рубли в валюту источника по курсу с наценкой. null, если курс не задан.</summary>
    public static decimal? TryRubToCurrency(decimal amountRub, decimal exchangeRate, decimal markupPercent)
    {
        if (exchangeRate <= 0m)
        {
            return null;
        }

        return decimal.Round(
            amountRub / (exchangeRate * (1m + markupPercent / 100m)),
            2,
            MidpointRounding.AwayFromZero);
    }

    /// <summary>Переводит рубли в юани по курсу с наценкой. null, если курс не задан.</summary>
    public static decimal? TryRubToCny(decimal amountRub, decimal exchangeRate, decimal markupPercent)
    {
        return TryRubToCurrency(amountRub, exchangeRate, markupPercent);
    }

    /// <summary>Пересчёт суммы из одной валюты в другую по курсам к рублю.</summary>
    public static decimal? Convert(decimal amount, string fromCurrency, string toCurrency, ImportCurrencyRates rates)
    {
        var from = rates.RateFor(fromCurrency);
        var to = rates.RateFor(toCurrency);
        if (from <= 0m || to <= 0m)
        {
            return null;
        }

        return decimal.Round(amount * from / to, 2, MidpointRounding.AwayFromZero);
    }

    public static ClientCardTotals CalculateClientCard(
        decimal priceCny,
        decimal exchangeRate,
        decimal markupPercent,
        decimal deliveryToVladivostokRub,
        decimal deliveryFromVladivostokRub,
        decimal inspectionRub,
        decimal customsClearanceRub)
    {
        var carPriceRub = CnyToRub(priceCny, exchangeRate, markupPercent);

        var totalRub = decimal.Round(
            carPriceRub +
            deliveryToVladivostokRub +
            deliveryFromVladivostokRub +
            inspectionRub +
            customsClearanceRub,
            2,
            MidpointRounding.AwayFromZero);

        return new ClientCardTotals(carPriceRub, totalRub);
    }
}


