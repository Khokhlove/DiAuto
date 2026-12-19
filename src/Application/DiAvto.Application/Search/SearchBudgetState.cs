using DiAvto.Domain;
using DiAvto.Application.Pricing;

namespace DiAvto.Application.Search;

/// <summary>
/// Состояние бюджета, общее для левой панели и формы поиска.
/// Живёт на странице поиска, чтобы расчёт и критерии использовали одни и те же значения.
/// </summary>
public sealed class SearchBudgetState
{
    public decimal? PriceFrom { get; set; }
    public decimal? PriceTo { get; set; }
    public PriceCurrency Currency { get; set; } = PriceCurrency.Cny;

    /// <summary>Валюта выбранного источника: CNY / JPY / KRW. Меняется при переключении площадки.</summary>
    public string LocalCurrency { get; set; } = "CNY";

    public decimal DeliveryToVladivostokAmount { get; set; }
    public string DeliveryToVladivostokCurrency { get; set; } = "CNY";

    public int EngineCc { get; set; } = 2000;
    public int PowerHp { get; set; } = 150;
    public int VehicleYear { get; set; } = DateTime.UtcNow.Year - 3;
    public string FuelKind { get; set; } = "petrol";
    public bool IsLegalEntity { get; set; }
    public bool UseResaleUtilization { get; set; }

    public bool IsDiesel => FuelKind is "diesel" or "diesel-hybrid";
    public bool IsElectric => FuelKind == "electric";

    public bool IncludeDeliveryToCity { get; set; }
    public int DeliveryFromVladivostokTariffId { get; set; }

    public List<ServiceTariff> ActiveTariffs { get; set; } = [];
    public ImportCurrencyRates Rates { get; set; } = new();
    public bool Loading { get; set; } = true;
    public string? Error { get; set; }

    public SearchBudgetPlan? BuildPlan()
    {
        if (Loading)
        {
            return null;
        }

        var cityTariff = ActiveTariffs.FirstOrDefault(x => x.Id == DeliveryFromVladivostokTariffId)
                         ?? ServiceTariffPicker.PickDefault(ForKind(ServiceTariffKind.DeliveryFromVladivostok));
        var brokerTariff = ServiceTariffPicker.PickDefault(ForKind(ServiceTariffKind.Broker));

        var template = new ImportPricingParameters
        {
            DeliveryToVladivostokAmount = DeliveryToVladivostokAmount,
            DeliveryToVladivostokCurrency = DeliveryToVladivostokCurrency,
            DeliveryToCityRub = cityTariff?.AmountRub ?? 0m,
            IncludeDeliveryToCity = IncludeDeliveryToCity,
            EngineCc = EngineCc,
            PowerHp = PowerHp,
            VehicleYear = VehicleYear,
            IsDiesel = IsDiesel,
            IsElectric = IsElectric,
            IsLegalEntity = IsLegalEntity,
            UseResaleUtilization = UseResaleUtilization,
            BrokerLaboratoryRub = brokerTariff?.AmountRub ?? 140_000m,
            Rates = Rates
        };

        return SearchBudgetPlanner.Build(PriceFrom, PriceTo, Currency, template, LocalCurrency);
    }

    public void ApplyDefaultTariffs()
    {
        DeliveryFromVladivostokTariffId = PickDefaultId(ServiceTariffKind.DeliveryFromVladivostok);
    }

    public List<ServiceTariff> ForKind(ServiceTariffKind kind)
    {
        return ActiveTariffs.Where(x => x.Kind == kind).ToList();
    }

    /// <summary>
    /// Переключает валюту бюджета и доставки на валюту источника.
    /// Введённые суммы бюджета пересчитываются по курсам, чтобы сумма не «прыгала».
    /// </summary>
    public void SwitchLocalCurrency(string localCurrency, ImportCurrencyRates? rates = null)
    {
        var next = string.IsNullOrWhiteSpace(localCurrency) ? "CNY" : localCurrency.Trim().ToUpperInvariant();
        var previous = string.IsNullOrWhiteSpace(LocalCurrency) ? "CNY" : LocalCurrency.Trim().ToUpperInvariant();

        // Если пользователь вручную выбрал рубли, не навязываем локальную валюту,
        // но валюту доставки всё равно приводим к валюте источника.
        if (Currency != PriceCurrency.Rub && !string.Equals(previous, next, StringComparison.OrdinalIgnoreCase))
        {
            if (rates is not null && PriceFrom is not null &&
                PricingCalculator.Convert(PriceFrom.Value, previous, next, rates) is { } convertedFrom)
            {
                PriceFrom = decimal.Round(convertedFrom, 0, MidpointRounding.AwayFromZero);
            }

            if (rates is not null && PriceTo is not null &&
                PricingCalculator.Convert(PriceTo.Value, previous, next, rates) is { } convertedTo)
            {
                PriceTo = decimal.Round(convertedTo, 0, MidpointRounding.AwayFromZero);
            }

            Currency = SourceCurrencies.ToPriceCurrency(next);
        }

        LocalCurrency = next;
        DeliveryToVladivostokCurrency = next;
    }

    private int PickDefaultId(ServiceTariffKind kind)
    {
        return ServiceTariffPicker.PickDefault(ForKind(kind))?.Id ?? 0;
    }
}


