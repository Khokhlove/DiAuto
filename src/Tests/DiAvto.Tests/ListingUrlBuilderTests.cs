using DiAvto.Application.Formatting;
using DiAvto.Domain;

namespace DiAvto.Tests;

public sealed class ListingUrlBuilderTests
{
    [Fact]
    public void Build_UsesDesktopTemplateWithDealerAndListingIds()
    {
        var url = ListingUrlBuilder.Build(
            "https://www.che168.com/dealer/{dealerid}/{infoid}.html",
            "60575573",
            "680357",
            fallbackUrl: null);

        Assert.Equal("https://www.che168.com/dealer/680357/60575573.html", url);
    }

    [Fact]
    public void Build_ConvertsLegacyMobileTemplateToDesktopWhenDealerIsKnown()
    {
        var url = ListingUrlBuilder.Build(
            "https://m.che168.com/cardetail/index?infoid={infoid}",
            "60575573",
            "680357",
            fallbackUrl: null);

        Assert.Equal("https://www.che168.com/dealer/680357/60575573.html", url);
    }

    [Fact]
    public void Build_ConvertsLegacyMobileUrlToDesktopWhenDealerIsKnown()
    {
        var url = ListingUrlBuilder.Build(
            template: null,
            externalId: "60575573",
            dealerId: "680357",
            fallbackUrl: "https://m.che168.com/cardetail/index?infoid=60575573");

        Assert.Equal("https://www.che168.com/dealer/680357/60575573.html", url);
    }

    [Fact]
    public void Build_KeepsMobileUrlWhenDealerIsUnknown()
    {
        const string mobileUrl = "https://m.che168.com/cardetail/index?infoid=60575573";

        var url = ListingUrlBuilder.Build(
            "https://www.che168.com/dealer/{dealerid}/{infoid}.html",
            "60575573",
            dealerId: null,
            fallbackUrl: mobileUrl);

        Assert.Equal(mobileUrl, url);
    }

    [Fact]
    public void Build_UsesCarListingSourceTemplate()
    {
        var listing = new CarListing
        {
            ExternalId = "60575573",
            DealerId = "680357",
            PublicUrl = "https://m.che168.com/cardetail/index?infoid=60575573",
            SourceSite = new SourceSite
            {
                DetailUrlTemplate = "https://www.che168.com/dealer/{dealerid}/{infoid}.html"
            }
        };

        Assert.Equal(
            "https://www.che168.com/dealer/680357/60575573.html",
            ListingUrlBuilder.Build(listing));
    }
}
