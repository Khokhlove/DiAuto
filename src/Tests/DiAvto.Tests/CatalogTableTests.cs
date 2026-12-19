using DiAvto.Application.Catalog;

namespace DiAvto.Tests;

public sealed class CatalogTableTests
{
    [Theory]
    [InlineData(null, "Не уточнён")]
    [InlineData(0, "до 50 тыс. км")]
    [InlineData(50_000, "до 50 тыс. км")]
    [InlineData(50_001, "свыше 50 до 100 тыс. км")]
    [InlineData(100_000, "свыше 50 до 100 тыс. км")]
    [InlineData(100_001, "свыше 100 до 150 тыс. км")]
    [InlineData(150_000, "свыше 100 до 150 тыс. км")]
    [InlineData(150_001, "свыше 150 тыс. км")]
    public void MileageBand_uses_boundaries_from_rules(int? mileage, string expected)
    {
        Assert.Equal(expected, CatalogTableRules.ResolveMileageBand(mileage));
    }

    [Fact]
    public void GroupKey_normalizes_typos_and_restyling()
    {
        var first = CatalogTableRules.BuildGroupKey("Китай", "Geely", "Emgrand S", 2022, "до 50 тыс. км");
        var second = CatalogTableRules.BuildGroupKey(" китай ", "Gelly", " Emgrand   S РЕСТАЙЛИНГ ", 2022, "до 50 тыс. км");

        Assert.Equal(first, second);
    }

    [Fact]
    public void GroupKey_normalizes_cyrillic_lookalikes_in_model()
    {
        var latin = CatalogTableRules.BuildGroupKey("Япония", "Honda", "CR-V", 2018, "до 50 тыс. км");
        var cyrillic = CatalogTableRules.BuildGroupKey("Япония", "Honda", "СR-V", 2018, "до 50 тыс. км");

        Assert.Equal(latin, cyrillic);
    }

    [Fact]
    public void Builder_averages_prices_and_keeps_descriptive_differences()
    {
        var items = new[]
        {
            Snapshot(price: 1_000_000m, mileage: 10_000, engine: "1.4T", power: "150", body: "Седан"),
            Snapshot(price: 1_500_000m, mileage: 20_000, engine: "2.0", power: "190", body: "Седан"),
            Snapshot(price: 1_250_000m, mileage: 90_000, engine: "1.4T", power: "150", body: "Хэтчбек")
        };

        var rows = CatalogGroupBuilder.Build(items);

        Assert.Equal(2, rows.Count);

        var lowMileage = rows.Single(x => x.Mileage == "до 50 тыс. км");
        Assert.Equal(1_250_000m, lowMileage.PriceFrom);
        Assert.Equal("1.4T / 2.0", lowMileage.Engine);
        Assert.Equal("150 / 190", lowMileage.Power);
        Assert.Equal("Седан", lowMileage.BodyType);

        var highMileage = rows.Single(x => x.Mileage == "свыше 50 до 100 тыс. км");
        Assert.Equal(1_250_000m, highMileage.PriceFrom);
        Assert.Equal("Хэтчбек", highMileage.BodyType);
    }

    [Fact]
    public void Builder_does_not_mix_years_or_countries()
    {
        var items = new[]
        {
            Snapshot(price: 1_000_000m, year: 2022),
            Snapshot(price: 2_000_000m, year: 2023),
            Snapshot(price: 3_000_000m, countryImport: "Япония")
        };

        var rows = CatalogGroupBuilder.Build(items);

        Assert.Equal(3, rows.Count);
        Assert.Equal([1_000_000m, 2_000_000m, 3_000_000m], rows.Select(x => x.PriceFrom!.Value).OrderBy(x => x).ToArray());
    }

    [Fact]
    public void Builder_sets_age_from_current_year_and_skips_free_offers()
    {
        var items = new[]
        {
            Snapshot(price: 0m, year: 2020),
            Snapshot(price: 900_000m, year: 2020)
        };

        var row = Assert.Single(CatalogGroupBuilder.Build(items, currentYear: 2026));

        Assert.Equal(6, row.Age);
        Assert.Equal(900_000m, row.PriceFrom);
        Assert.Contains("1 из 2", row.Note);
    }

    [Fact]
    public void Builder_uses_source_label_and_no_price_note()
    {
        var row = Assert.Single(CatalogGroupBuilder.Build(
            [Snapshot(price: 0m)],
            sourceLabel: "Autolife Japan",
            noPriceNote: "Цена по запросу: аукционный лот без публичной цены."));

        Assert.Null(row.PriceFrom);
        Assert.Equal("Цена по запросу: аукционный лот без публичной цены.", row.Note);
    }

    [Theory]
    [InlineData(null, 1_000_000, "1000000")]
    [InlineData("900000", 1_000_000, "900000 / 1000000")]
    [InlineData("900000 / 1000000", 1_000_000, "900000 / 1000000")]
    [InlineData("900000", null, "900000")]
    [InlineData(null, null, null)]
    public void OldPrice_keeps_unique_previous_values(string? oldPrice, int? previous, string? expected)
    {
        decimal? previousPrice = previous is null ? null : previous.Value;
        Assert.Equal(expected, CatalogTableRules.MergeOldPrice(oldPrice, previousPrice));
    }

    [Fact]
    public void Brand_country_is_resolved_for_known_brands()
    {
        Assert.Equal("Китай", CatalogTableRules.ResolveCountryBrand("Haval"));
        Assert.Equal("Япония", CatalogTableRules.ResolveCountryBrand("Toyota"));
        Assert.Equal("Германия", CatalogTableRules.ResolveCountryBrand("BMW"));
        Assert.Null(CatalogTableRules.ResolveCountryBrand("НеизвестнаяМарка"));
    }

    private static CatalogListingSnapshot Snapshot(
        decimal price = 1_000_000m,
        int? year = 2022,
        int? mileage = 10_000,
        string countryImport = "Китай",
        string engine = "1.4T",
        string power = "150",
        string body = "Седан")
    {
        return new CatalogListingSnapshot
        {
            Brand = "Audi",
            Model = "A3L",
            CountryImport = countryImport,
            Year = year,
            MileageKm = mileage,
            BodyType = body,
            Engine = engine,
            Gearbox = "АКПП",
            Power = power,
            PriceRub = price,
            Url = "https://www.che168.com/dealer/1/1.html"
        };
    }
}
