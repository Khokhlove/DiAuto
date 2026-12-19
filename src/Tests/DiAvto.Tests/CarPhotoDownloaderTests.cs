using System.IO.Compression;
using System.Net;
using System.Text;
using DiAvto.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace DiAvto.Tests;

public class CarPhotoDownloaderTests
{
    [Fact]
    public void NormalizeUrls_SkipsPrivateAndInvalidUrls_AndDeduplicates()
    {
        var urls = CarPhotoDownloader.NormalizeUrls(
        [
            "https://cdn.example.com/a.jpg",
            "https://cdn.example.com/a.jpg",
            "http://127.0.0.1/photo.jpg",
            "http://192.168.1.20/photo.jpg",
            "file:///etc/passwd",
            "/images/local.jpg",
            "https://cdn.example.com/b.png"
        ]);

        Assert.Equal(2, urls.Count);
        Assert.Equal("https://cdn.example.com/a.jpg", urls[0]);
        Assert.Equal("https://cdn.example.com/b.png", urls[1]);
    }

    [Fact]
    public void NormalizeUrls_UsesFallbackImage_WhenPhotosEmpty()
    {
        var urls = CarPhotoDownloader.NormalizeUrls([], "https://cdn.example.com/fallback.webp");

        Assert.Single(urls);
        Assert.Equal("https://cdn.example.com/fallback.webp", urls[0]);
    }

    [Fact]
    public async Task WriteZipAsync_PacksAvailablePhotos_AndSkipsBroken()
    {
        var handler = new FakePhotoHandler();
        var downloader = new CarPhotoDownloader(
            new FakeHttpClientFactory(handler),
            NullLogger<CarPhotoDownloader>.Instance);

        await using var output = new MemoryStream();
        var added = await downloader.WriteZipAsync(
            output,
            [
                "https://cdn.example.com/first.jpg",
                "https://cdn.example.com/missing.jpg",
                "https://cdn.example.com/second.png"
            ]);

        Assert.Equal(2, added);

        output.Position = 0;
        using var archive = new ZipArchive(output, ZipArchiveMode.Read);
        Assert.Equal(2, archive.Entries.Count);
        Assert.Equal("01.jpg", archive.Entries[0].FullName);
        Assert.Equal("02.png", archive.Entries[1].FullName);

        await using var first = archive.Entries[0].Open();
        using var reader = new StreamReader(first, Encoding.UTF8);
        Assert.Equal("jpeg-bytes", await reader.ReadToEndAsync());

        await using var second = archive.Entries[1].Open();
        using var reader2 = new StreamReader(second, Encoding.UTF8);
        Assert.Equal("png-bytes", await reader2.ReadToEndAsync());
    }

    [Fact]
    public void ResolveExtension_PrefersContentType_AndFallsBackToUrl()
    {
        Assert.Equal(".jpg", CarPhotoDownloader.ResolveExtension("image/jpeg", "https://cdn.example.com/a.png"));
        Assert.Equal(".webp", CarPhotoDownloader.ResolveExtension(null, "https://cdn.example.com/a.webp?x=1"));
        Assert.Equal(".jpg", CarPhotoDownloader.ResolveExtension(null, "https://cdn.example.com/a"));
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false);
    }

    private sealed class FakePhotoHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.AbsoluteUri ?? "";
            if (url.EndsWith("missing.jpg", StringComparison.Ordinal))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            var isPng = url.EndsWith("second.png", StringComparison.Ordinal);
            var content = new ByteArrayContent(Encoding.UTF8.GetBytes(isPng ? "png-bytes" : "jpeg-bytes"));
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(isPng ? "image/png" : "image/jpeg");
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = content });
        }
    }
}
