using DiAvto.Application.Catalog;
using DiAvto.Application.Formatting;
using DiAvto.Application.Pricing;
using DiAvto.Application.Search;
using DiAvto.Domain;

namespace DiAvto.Tests;

public class BrokerAndLocalizationTests
{
    [Fact]
    public void ServiceTariffKinds_ContainsBroker()
    {
        Assert.Contains(ServiceTariffKind.Broker, ServiceTariffKinds.All);
        Assert.Equal("Брокер и лаборатория", ServiceTariffKinds.Title(ServiceTariffKind.Broker));
    }

    [Fact]
    public void ImportPricing_UsesConfiguredBrokerTariff()
    {
        var breakdown = ImportPricingCalculator.Calculate(new ImportPricingParameters
        {
            CarPrice = 1_000_000m,
            CarCurrency = "RUB",
            BrokerLaboratoryRub = 250_000m,
            Rates = new ImportCurrencyRates { CnyRub = 10m, EurRub = 100m }
        });

        Assert.Equal(250_000m, breakdown.BrokerLaboratoryRub);
        Assert.Contains(breakdown.Lines, x => x.Title.Contains("Брокер", StringComparison.Ordinal));
    }

    [Fact]
    public void CarSpecTranslator_RemovesUnknownChineseInsteadOfShowingIt()
    {
        Assert.Equal("", CarSpecTranslator.Translate("未知品牌"));

        var title = CarSpecTranslator.BuildTitle(
            "未知品牌",
            "未知车型",
            2020,
            "2.0T",
            "自动",
            "未知品牌 未知车型 2020");

        Assert.DoesNotContain("未", title);
        Assert.Contains("2020", title);
        Assert.Contains("Автомат", title);
    }

    [Fact]
    public void BrandLocalization_TranslatesNewChineseBrands()
    {
        Assert.Equal("Jetour", BrandLocalization.GetRussianName("捷途"));
        Assert.Equal("Exeed", BrandLocalization.GetRussianName("星途"));
        Assert.Equal("Deepal", BrandLocalization.GetRussianName("深蓝"));
    }

    [Fact]
    public void CarSpecTranslator_KeepsImportAndLocalSeriesApart()
    {
        Assert.Equal("A4", CarSpecTranslator.TranslateSeries("奥迪A4", "奥迪"));
        Assert.Equal("A4 (импорт)", CarSpecTranslator.TranslateSeries("奥迪A4(进口)", "奥迪"));
        Assert.Equal("A4", CarSpecTranslator.NormalizeSeriesSuffixes("A4()"));
        Assert.Equal("3 Series PHEV", CarSpecTranslator.TranslateSeries("宝马3系新能源", "宝马"));
    }

    [Fact]
    public void CarSpecTranslator_KeepsClosingBracketAndTranslatesHybridSuffixes()
    {
        Assert.Equal("RAV4 PHEV (импорт)", CarSpecTranslator.TranslateSeries("丰田RAV4新能源(进口)", "丰田"));
        Assert.Equal("RAV4 Hybrid E+", CarSpecTranslator.TranslateSeries("RAV4荣放双擎E+", "丰田"));
        Assert.Equal("Venza (импорт)", CarSpecTranslator.TranslateSeries("丰田威飒(进口)", "丰田"));
        Assert.Equal("Vito PHEV (импорт)", CarSpecTranslator.TranslateSeries("奔驰威霆新能源(进口)", "奔驰"));
        Assert.Equal("A-Class AMG (импорт)", CarSpecTranslator.TranslateSeries("奔驰A级AMG(进口)", "奔驰"));
        Assert.Equal("Passat Variant PHEV", CarSpecTranslator.TranslateSeries("大众蔚揽新能源", "大众"));
        Assert.Equal("S60 PHEV", CarSpecTranslator.TranslateSeries("沃尔沃S60插电式混动", "沃尔沃"));
    }

    [Fact]
    public void CarSpecTranslator_RejectsSuffixOnlySeriesLabels()
    {
        Assert.True(CarSpecTranslator.IsMeaninglessSeriesLabel("импорт"));
        Assert.True(CarSpecTranslator.IsMeaninglessSeriesLabel("(импорт)"));
        Assert.True(CarSpecTranslator.IsMeaninglessSeriesLabel("за рубежом"));
        Assert.True(CarSpecTranslator.IsMeaninglessSeriesLabel("PHEV"));
        Assert.True(CarSpecTranslator.IsMeaninglessSeriesLabel("PHEV (за рубежом)"));
        Assert.True(CarSpecTranslator.IsMeaninglessSeriesLabel("Hybrid E+"));
        Assert.False(CarSpecTranslator.IsMeaninglessSeriesLabel("RAV4 (импорт)"));
        Assert.False(CarSpecTranslator.IsMeaninglessSeriesLabel("RAV4 Hybrid E+"));
        Assert.False(CarSpecTranslator.IsMeaninglessSeriesLabel("Venza (за рубежом)"));
        Assert.Equal("", CarSpecTranslator.TranslateSeries("未知车型(进口)"));
    }

    [Fact]
    public void SearchCriteriaValidator_RejectsInvalidPowerRange()
    {
        var criteria = new SearchCriteria
        {
            BrandId = 1,
            PowerHpFrom = 300,
            PowerHpTo = 100
        };

        Assert.Throws<ArgumentException>(() => SearchCriteriaValidator.Validate(criteria));
    }
}
