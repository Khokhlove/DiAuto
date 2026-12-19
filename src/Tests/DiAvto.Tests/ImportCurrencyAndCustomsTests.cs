using DiAvto.Application.Pricing;
using DiAvto.Application.Search;
using DiAvto.UI.Formatting;

namespace DiAvto.Tests;

public class ImportCurrencyAndCustomsTests
{
    [Fact]
    public void SourceCurrencies_MapsSourceKeysToLocalCurrencies()
    {
        Assert.Equal("CNY", SourceCurrencies.ForSourceKey("che168"));
        Assert.Equal("CNY", SourceCurrencies.ForSourceKey("dongchedi"));
        Assert.Equal("JPY", SourceCurrencies.ForSourceKey("autolife"));
        Assert.Equal("KRW", SourceCurrencies.ForSourceKey("encar"));

        Assert.Equal(PriceCurrency.Jpy, SourceCurrencies.ToPriceCurrency("JPY"));
        Assert.Equal(PriceCurrency.Krw, SourceCurrencies.ToPriceCurrency("KRW"));
        Assert.Equal("Корея", SourceCurrencies.CountryForSourceKey("encar"));
        Assert.Equal("Япония", SourceCurrencies.CountryForSourceKey("autolife"));
        Assert.Equal("Китай", SourceCurrencies.CountryForSourceKey("dongchedi"));
    }

    [Fact]
    public void DisplayFormat_UsesLocalCurrencySymbols()
    {
        Assert.Equal("1\u00A0000 ₩", DisplayFormat.Money(1000m, "KRW"));
        Assert.Equal("2\u00A0500 ¥", DisplayFormat.Money(2500m, "JPY"));
        Assert.Equal("2\u00A0500 ¥", DisplayFormat.Money(2500m, "CNY"));
        Assert.Equal("Иена / Рубль", SourceCurrencies.PairTitle("JPY"));
    }

    [Fact]
    public void Calculate_ElectricPersonal_UsesValueDutyAndElectricUtilization()
    {
        // Электромобиль: объём ДВС = 0, пошлина 15% от стоимости, утильсбор по мощности.
        var result = CustomsCalculator.Calculate(
            customsValueRub: 2_000_000m,
            engineCc: 0,
            powerHp: 150,
            vehicleYear: DateTime.UtcNow.Year,
            isDiesel: false,
            isElectric: true,
            isLegalEntity: false,
            useResaleUtilization: false,
            eurRubRate: 90.8136m);

        Assert.Equal(300_000m, result.DutyRub);
        Assert.Equal(1_300_000m, result.PersonalUtilizationRub);
        Assert.Equal(13_541m, result.CustomsFeeRub);
        Assert.Equal(1_613_541m, result.TotalRub);
        Assert.Equal(0m, result.ExciseRub);
        Assert.Equal(0m, result.VatRub);
    }

    [Fact]
    public void Calculate_ElectricPersonalLowPower_UsesPreferentialUtilization()
    {
        var result = CustomsCalculator.Calculate(
            customsValueRub: 1_000_000m,
            engineCc: 0,
            powerHp: 80,
            vehicleYear: DateTime.UtcNow.Year,
            isDiesel: false,
            isElectric: true,
            isLegalEntity: false,
            useResaleUtilization: false,
            eurRubRate: 90.8136m);

        Assert.Equal(150_000m, result.DutyRub);
        Assert.Equal(3_400m, result.PersonalUtilizationRub);
        Assert.Equal(4_924m, result.CustomsFeeRub);
        Assert.Equal(158_324m, result.TotalRub);
    }

    [Fact]
    public void Calculate_ElectricLegalEntity_AddsExciseAndVat22()
    {
        var result = CustomsCalculator.Calculate(
            customsValueRub: 2_000_000m,
            engineCc: 0,
            powerHp: 150,
            vehicleYear: DateTime.UtcNow.Year,
            isDiesel: false,
            isElectric: true,
            isLegalEntity: true,
            useResaleUtilization: false,
            eurRubRate: 90.8136m);

        Assert.Equal(300_000m, result.DutyRub);
        Assert.Equal(9_600m, result.ExciseRub);
        Assert.Equal(508_112m, result.VatRub); // 22% от (2 000 000 + 300 000 + 9 600)
        Assert.Equal(1_300_000m, result.UtilizationFeeRub);
        Assert.Equal(13_541m, result.CustomsFeeRub);
        Assert.Equal(2_131_253m, result.TotalRub);
    }

    [Fact]
    public void BudgetPlanner_ForJapan_CountsBudgetInYen()
    {
        var template = new ImportPricingParameters
        {
            EngineCc = 2000,
            PowerHp = 150,
            VehicleYear = DateTime.UtcNow.Year - 2,
            Rates = new ImportCurrencyRates
            {
                CnyRub = 12m,
                EurRub = 100m,
                JpyRub = 0.6m,
                KrwRub = 0.07m
            }
        };

        var plan = SearchBudgetPlanner.Build(
            budgetFrom: null,
            budgetTo: 3_000_000m,
            PriceCurrency.Jpy,
            template,
            localCurrency: "JPY");

        Assert.Equal("JPY", plan.LocalCurrency);
        Assert.Equal(PriceCurrency.Jpy, plan.Currency);
        Assert.Equal(3_000_000m, plan.BudgetToLocal);
        Assert.Equal(1_800_000m, plan.BudgetToRub);
        Assert.NotNull(plan.CarBudgetToLocal);
        Assert.True(plan.CarBudgetToLocal > 0m);
        Assert.True(plan.CarBudgetToLocal < 3_000_000m);
        Assert.NotNull(plan.ExpensesLocal);

        // Проверка обратного расчёта: автомобиль в иенах + расходы укладываются в бюджет.
        var check = ImportPricingCalculator.Calculate(new ImportPricingParameters
        {
            CarPrice = plan.CarBudgetToLocal!.Value,
            CarCurrency = "JPY",
            EngineCc = 2000,
            PowerHp = 150,
            VehicleYear = DateTime.UtcNow.Year - 2,
            BrokerLaboratoryRub = 140_000m,
            InspectionCny = 900m,
            Rates = template.Rates
        });
        Assert.True(check.TotalRub <= 1_800_000m);
    }

    [Fact]
    public void BudgetPlanner_ForKorea_ConvertsWonBudget()
    {
        var template = new ImportPricingParameters
        {
            EngineCc = 2000,
            PowerHp = 150,
            VehicleYear = DateTime.UtcNow.Year - 2,
            Rates = new ImportCurrencyRates
            {
                CnyRub = 12m,
                EurRub = 100m,
                JpyRub = 0.6m,
                KrwRub = 0.07m
            }
        };

        var plan = SearchBudgetPlanner.Build(
            budgetFrom: null,
            budgetTo: 30_000_000m,
            PriceCurrency.Krw,
            template,
            localCurrency: "KRW");

        Assert.Equal("KRW", plan.LocalCurrency);
        Assert.Equal(PriceCurrency.Krw, plan.Currency);
        Assert.Equal(30_000_000m, plan.BudgetToLocal);
        Assert.Equal(2_100_000m, plan.BudgetToRub);
        Assert.NotNull(plan.CarBudgetToLocal);
        Assert.True(plan.CarBudgetToLocal > 0m);
        Assert.True(plan.CarBudgetToLocal < 30_000_000m);
        Assert.Null(plan.BudgetToCny);
    }

    [Fact]
    public void BudgetPlanner_RubBudget_ForJapan_ComputesYenCarLimit()
    {
        var template = new ImportPricingParameters
        {
            EngineCc = 2000,
            PowerHp = 150,
            VehicleYear = DateTime.UtcNow.Year - 2,
            Rates = new ImportCurrencyRates { CnyRub = 12m, EurRub = 100m, JpyRub = 0.6m, KrwRub = 0.07m }
        };

        var plan = SearchBudgetPlanner.Build(2_500_000m, 3_000_000m, PriceCurrency.Rub, template, "JPY");

        Assert.Equal("JPY", plan.LocalCurrency);
        Assert.Equal(2_500_000m, plan.BudgetFromRub);
        Assert.Equal(3_000_000m, plan.BudgetToRub);
        Assert.NotNull(plan.CarBudgetToLocal);
        Assert.True(plan.CarBudgetToLocal > 0m);
        Assert.NotNull(plan.CarBudgetToRub);
    }

    [Fact]
    public void BudgetState_SwitchLocalCurrency_ConvertsAmounts()
    {
        var state = new SearchBudgetState
        {
            PriceFrom = 100_000m,
            PriceTo = 200_000m,
            Currency = PriceCurrency.Cny,
            LocalCurrency = "CNY"
        };
        var rates = new ImportCurrencyRates { CnyRub = 12m, JpyRub = 0.6m, KrwRub = 0.07m, EurRub = 100m };

        state.SwitchLocalCurrency("JPY", rates);

        Assert.Equal("JPY", state.LocalCurrency);
        Assert.Equal(PriceCurrency.Jpy, state.Currency);
        Assert.Equal("JPY", state.DeliveryToVladivostokCurrency);
        Assert.Equal(2_000_000m, state.PriceFrom); // 100 000 CNY * 12 / 0.6
        Assert.Equal(4_000_000m, state.PriceTo);

        state.SwitchLocalCurrency("KRW", rates);
        Assert.Equal("KRW", state.LocalCurrency);
        Assert.Equal(PriceCurrency.Krw, state.Currency);
        Assert.Equal(17_142_857m, state.PriceFrom); // 2 000 000 JPY * 0,6 / 0,07
        Assert.Equal(34_285_714m, state.PriceTo);
    }
}
