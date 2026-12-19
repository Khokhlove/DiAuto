using DiAvto.Application.Formatting;

namespace DiAvto.Tests;

public sealed class ClientCardUrlBuilderTests
{
    [Fact]
    public void BuildPath_AddsBrandAndModelSlugs()
    {
        var path = ClientCardUrlBuilder.BuildPath("abc123", "Audi", "A3");

        Assert.Equal("/card/audi/a3/abc123", path);
    }

    [Fact]
    public void BuildPath_TransliteratesCyrillic()
    {
        var path = ClientCardUrlBuilder.BuildPath("abc123", "Mercedes-Benz", "С-Класс");

        Assert.Equal("/card/mercedes-benz/s-klass/abc123", path);
    }

    [Fact]
    public void BuildPath_TranslatesChineseBrandAndModel()
    {
        var path = ClientCardUrlBuilder.BuildPath("abc123", "奥迪", "奥迪A4");

        Assert.Equal("/card/audi/a4/abc123", path);
    }

    [Fact]
    public void BuildPath_UsesFallbacksForEmptyNames()
    {
        var path = ClientCardUrlBuilder.BuildPath("abc123", null, " ");

        Assert.Equal("/card/brand/model/abc123", path);
    }

    [Fact]
    public void Build_UsesPublicBaseUrlWithoutTrailingSlash()
    {
        var url = ClientCardUrlBuilder.Build("https://diautogo.ru/", "abc123", "Toyota", "RAV4");

        Assert.Equal("https://diautogo.ru/card/toyota/rav4/abc123", url);
    }
}
