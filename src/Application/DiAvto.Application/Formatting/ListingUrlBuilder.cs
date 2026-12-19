using DiAvto.Domain;

namespace DiAvto.Application.Formatting;

/// <summary>
/// Строит публичную ссылку на карточку автомобиля.
/// Для che168 стандартная (desktop) страница имеет вид
/// https://www.che168.com/dealer/{dealerid}/{infoid}.html,
/// а мобильная — https://m.che168.com/cardetail/index?infoid={infoid}.
/// </summary>
public static class ListingUrlBuilder
{
    public static string? Build(CarListing listing)
    {
        return Build(
            listing.SourceSite?.DetailUrlTemplate,
            listing.ExternalId,
            listing.DealerId,
            listing.PublicUrl);
    }

    public static string? Build(
        string? template,
        string? externalId,
        string? dealerId,
        string? fallbackUrl)
    {
        if (!string.IsNullOrWhiteSpace(template) && !string.IsNullOrWhiteSpace(externalId))
        {
            if (template.Contains("m.che168.com/cardetail/index", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(dealerId))
            {
                return BuildChe168DesktopUrl(dealerId, externalId);
            }

            var needsDealer = template.Contains("{dealerid}", StringComparison.OrdinalIgnoreCase);
            if (!needsDealer || !string.IsNullOrWhiteSpace(dealerId))
            {
                var url = template.Replace(
                    "{infoid}",
                    Uri.EscapeDataString(externalId),
                    StringComparison.OrdinalIgnoreCase);

                if (needsDealer)
                {
                    url = url.Replace(
                        "{dealerid}",
                        Uri.EscapeDataString(dealerId!),
                        StringComparison.OrdinalIgnoreCase);
                }

                return url;
            }
        }

        return NormalizeLegacy(fallbackUrl, dealerId);
    }

    public static string BuildChe168DesktopUrl(string dealerId, string externalId)
    {
        return $"https://www.che168.com/dealer/{Uri.EscapeDataString(dealerId)}/{Uri.EscapeDataString(externalId)}.html";
    }

    /// <summary>
    /// Старые записи хранят мобильную ссылку. Если известен ID дилера,
    /// заменяем её на стандартную страницу, не меняя данные в БД.
    /// </summary>
    private static string? NormalizeLegacy(string? publicUrl, string? dealerId)
    {
        if (string.IsNullOrWhiteSpace(publicUrl) || string.IsNullOrWhiteSpace(dealerId))
        {
            return publicUrl;
        }

        if (!Uri.TryCreate(publicUrl, UriKind.Absolute, out var uri))
        {
            return publicUrl;
        }

        if (!uri.Host.Equals("m.che168.com", StringComparison.OrdinalIgnoreCase) ||
            !uri.AbsolutePath.Equals("/cardetail/index", StringComparison.OrdinalIgnoreCase))
        {
            return publicUrl;
        }

        var externalId = GetQueryValue(uri, "infoid");
        return string.IsNullOrWhiteSpace(externalId)
            ? publicUrl
            : BuildChe168DesktopUrl(dealerId, externalId);
    }

    private static string? GetQueryValue(Uri uri, string key)
    {
        var query = uri.Query.TrimStart('?');

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts[0].Equals(key, StringComparison.OrdinalIgnoreCase))
            {
                return parts.Length > 1 ? Uri.UnescapeDataString(parts[1]) : "";
            }
        }

        return null;
    }
}
