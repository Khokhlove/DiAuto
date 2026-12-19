using System.Globalization;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace DiAvto.ManagerSite.Features.Marketplaces.Autolife;

/// <summary>
/// Парсер японского аукциона auc.autolife-auction.ru.
/// Сайт отдаёт страницу в windows-1251, а поиск — через AJAX-форму
/// aj_neo?file=loader. Цены видны только авторизованным пользователям,
/// поэтому в гостевом режиме лоты доступны без цены.
/// </summary>
public sealed class AutolifeClient : IMarketplaceClient, IDisposable
{
    private static readonly SemaphoreSlim PageLock = new(1, 1);
    private static readonly CookieContainer SharedCookies = new();
    private static string? _pageCache;
    private static DateTime _pageCachedAt;
    private static bool _loginAttempted;

    private readonly AutolifeOptions _options;
    private readonly ILogger<AutolifeClient> _logger;
    private readonly HttpClient _http;

    static AutolifeClient()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public AutolifeClient(
        IOptions<AutolifeOptions> options,
        ILogger<AutolifeClient> logger)
    {
        _options = options.Value;
        _logger = logger;

        var handler = new HttpClientHandler
        {
            CookieContainer = SharedCookies,
            UseCookies = true,
            AutomaticDecompression = DecompressionMethods.All
        };

        _http = new HttpClient(handler)
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 10, 120))
        };

        _http.DefaultRequestHeaders.UserAgent.ParseAdd(_options.UserAgent);
        _http.DefaultRequestHeaders.Accept.ParseAdd("*/*");
        _http.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ru-RU,ru;q=0.9,en;q=0.8");
        _http.DefaultRequestHeaders.Referrer = new Uri($"{BaseUrl}/japan");
    }

    public string Key => "autolife";

    public string DisplayName => "Autolife Japan · японские аукционы";

    private string BaseUrl => _options.BaseUrl.TrimEnd('/');

    public async Task<IReadOnlyList<MarketplaceBrand>> GetBrandsAsync(CancellationToken cancellationToken = default)
    {
        var page = await GetPageAsync(false, cancellationToken);
        var raw = ExtractTextarea(page, "manuf_str");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var result = new List<MarketplaceBrand>();
        var order = 0;

        foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            var id = entry[..separator].Trim();
            var name = WebUtility.HtmlDecode(entry[(separator + 1)..].Trim());
            if (id == "0" || string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            result.Add(new MarketplaceBrand(id, name, null, null, ++order));
        }

        return result
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<IReadOnlyList<MarketplaceSeries>> GetSeriesAsync(
        string brandExternalId,
        CancellationToken cancellationToken = default)
    {
        var page = await GetPageAsync(false, cancellationToken);
        var raw = ExtractTextarea(page, "model_str");
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        var result = new List<MarketplaceSeries>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in raw.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = entry.IndexOf(':');
            if (separator <= 0)
            {
                continue;
            }

            if (!entry[..separator].Trim().Equals(brandExternalId, StringComparison.Ordinal))
            {
                continue;
            }

            var value = WebUtility.HtmlDecode(entry[(separator + 1)..].Trim());
            var match = Regex.Match(value, @"^(?<name>.+?)\s*\((?<count>\d+)\)$", RegexOptions.CultureInvariant);
            if (!match.Success)
            {
                continue;
            }

            var name = match.Groups["name"].Value.Trim();
            if (string.IsNullOrWhiteSpace(name) || name.Contains("Не указано", StringComparison.Ordinal))
            {
                continue;
            }

            if (!seen.Add(name))
            {
                continue;
            }

            result.Add(new MarketplaceSeries(
                name,
                name,
                null,
                null,
                $"{match.Groups["count"].Value} лотов"));
        }

        return result
            .OrderBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<AutolifeSearchResult> SearchLotsAsync(
        AutolifeSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        var page = await GetPageAsync(false, cancellationToken);
        var values = ParseFormDefaults(page);

        values["vendor"] = query.BrandId;
        values["model"] = string.IsNullOrWhiteSpace(query.Model) ? "Any" : query.Model;
        values["page"] = Math.Max(1, query.Page).ToString(CultureInfo.InvariantCulture);
        values["list_size"] = Math.Clamp(query.PageSize, 1, 50).ToString(CultureInfo.InvariantCulture);
        values["year"] = query.YearFrom?.ToString(CultureInfo.InvariantCulture) ?? "";
        values["year2"] = query.YearTo?.ToString(CultureInfo.InvariantCulture) ?? "";
        values["probeg"] = "";
        values["probeg2"] = query.MileageMaxKm is > 0
            ? Math.Round(query.MileageMaxKm.Value / 1000m, 0, MidpointRounding.AwayFromZero)
                .ToString("0", CultureInfo.InvariantCulture)
            : "";
        values["url_loader"] = "aj_neo?file=loader";
        values["is_stat"] = "0";
        values["sort_ord"] = "";

        var url = $"{BaseUrl}/aj_neo?file=loader&ajx={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-xml";
        using var content = new FormUrlEncodedContent(values);
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Referrer = new Uri($"{BaseUrl}/japan");
        request.Headers.Add("Origin", BaseUrl);
        request.Headers.Add("X-Requested-With", "XMLHttpRequest");

        using var response = await _http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var text = Decode(bytes);

        // Ответ приходит как JS-строка tpl_poisk с экранированными кавычками.
        // Снимаем экранирование, чтобы разобрать вложенный объект data.
        var normalized = text.Replace("\\\"", "\"").Replace("\\'", "'");
        var navi = ParseObject(ExtractBalanced(normalized, "navi:{") ?? "");
        var body = ExtractBalanced(normalized, "body:[") ?? "";
        var lots = ParseObjects(body)
            .Select(x => ParseLot(x, BaseUrl))
            .Where(x => !string.IsNullOrWhiteSpace(x.ExternalId))
            .ToList();

        var total = ParseInt(navi.GetValueOrDefault("rows")) ?? lots.Count;
        var pageSize = ParseInt(navi.GetValueOrDefault("limit_step")) ?? Math.Max(1, query.PageSize);
        var currentPage = ParseInt(navi.GetValueOrDefault("page")) ?? Math.Max(1, query.Page);

        return new AutolifeSearchResult
        {
            Lots = lots,
            Total = total,
            Page = currentPage,
            PageSize = pageSize,
            IsGuest = navi.GetValueOrDefault("is_user") == "0"
        };
    }

    public async Task<MarketplaceSearchPage> SearchAsync(
        MarketplaceSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        var result = await SearchLotsAsync(
            new AutolifeSearchQuery
            {
                BrandId = query.BrandExternalId,
                Model = query.SeriesExternalId,
                YearFrom = query.YearFrom,
                YearTo = query.YearTo,
                MileageMaxKm = query.MileageMaxKm,
                Page = Math.Max(1, query.PageIndex),
                PageSize = Math.Clamp(query.PageSize, 1, 50)
            },
            cancellationToken);

        return new MarketplaceSearchPage
        {
            TotalCount = result.Total,
            PageIndex = result.Page,
            PageCount = result.PageCount,
            Items = result.Lots.Select(lot => new MarketplaceSearchItem
            {
                ExternalId = lot.ExternalId,
                Title = lot.Title ?? $"Лот {lot.LotNumber}",
                BrandName = null,
                SeriesName = lot.ModelCode,
                SpecName = lot.Grade,
                PriceCny = 0m,
                Year = lot.Year,
                MileageKm = lot.MileageKm,
                CityName = lot.Auction,
                ImageUrl = lot.PhotoUrl,
                PhotoCount = string.IsNullOrWhiteSpace(lot.PhotoUrl) ? 0 : 1,
                Displacement = lot.EngineCc is > 0
                    ? (lot.EngineCc.Value / 1000m).ToString("0.0", CultureInfo.InvariantCulture)
                    : null,
                PublicUrl = lot.DetailUrl
            }).ToList()
        };
    }

    public Task<MarketplaceCarDetails> GetCarDetailsAsync(
        string externalId,
        CancellationToken cancellationToken = default)
    {
        return Task.FromResult(new MarketplaceCarDetails
        {
            ExternalId = externalId,
            Title = $"Лот Autolife {externalId}",
            PriceCny = 0m,
            PublicUrl = $"{BaseUrl}/aj-{Uri.EscapeDataString(externalId)}.htm"
        });
    }

    public async Task<MarketplaceHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var page = await GetPageAsync(true, cancellationToken);
            var brands = ExtractTextarea(page, "manuf_str");
            return new MarketplaceHealth(
                !string.IsNullOrWhiteSpace(brands),
                string.IsNullOrWhiteSpace(brands)
                    ? "Страница открылась, но список марок не найден."
                    : "Autolife отвечает, список марок получен.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MarketplaceHealth(false, $"Autolife недоступен: {ex.Message}");
        }
    }

    private async Task<string> GetPageAsync(bool force, CancellationToken cancellationToken)
    {
        if (!force && _pageCache is not null && DateTime.UtcNow - _pageCachedAt < TimeSpan.FromMinutes(10))
        {
            return _pageCache;
        }

        await PageLock.WaitAsync(cancellationToken);
        try
        {
            if (!force && _pageCache is not null && DateTime.UtcNow - _pageCachedAt < TimeSpan.FromMinutes(10))
            {
                return _pageCache;
            }

            if (!_loginAttempted && !string.IsNullOrWhiteSpace(_options.Login) && !string.IsNullOrWhiteSpace(_options.Password))
            {
                _loginAttempted = true;
                await TryLoginAsync(cancellationToken);
            }

            var bytes = await _http.GetByteArrayAsync($"{BaseUrl}/japan", cancellationToken);
            _pageCache = Decode(bytes);
            _pageCachedAt = DateTime.UtcNow;
            return _pageCache;
        }
        finally
        {
            PageLock.Release();
        }
    }

    private async Task TryLoginAsync(CancellationToken cancellationToken)
    {
        try
        {
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["username"] = _options.Login!,
                ["password"] = _options.Password!,
                ["is_login"] = "1",
                ["ref"] = "aj_neo"
            });

            using var response = await _http.PostAsync($"{BaseUrl}/set", content, cancellationToken);
            _logger.LogInformation(
                "Autolife: попытка входа завершена со статусом {Status}.",
                (int)response.StatusCode);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Autolife: не удалось выполнить вход.");
        }
    }

    private static Dictionary<string, string> ParseFormDefaults(string page)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var start = page.IndexOf("<form id=poisk", StringComparison.OrdinalIgnoreCase);
        if (start < 0)
        {
            return values;
        }

        var end = page.IndexOf("</form>", start, StringComparison.OrdinalIgnoreCase);
        if (end < 0)
        {
            return values;
        }

        var form = page[start..end];
        foreach (Match match in Regex.Matches(form, @"<input\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
        {
            var name = GetAttribute(match.Value, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                continue;
            }

            values[name] = WebUtility.HtmlDecode(GetAttribute(match.Value, "value") ?? "");
        }

        return values;
    }

    private static AutolifeLot ParseLot(string objectText, string baseUrl)
    {
        var values = ParseObject(objectText);

        var id = values.GetValueOrDefault("a") ?? "";
        var photo = values.GetValueOrDefault("x");
        if (string.IsNullOrWhiteSpace(photo))
        {
            photo = values.GetValueOrDefault("y");
        }
        var detailUrl = string.IsNullOrWhiteSpace(id)
            ? null
            : $"{baseUrl.TrimEnd('/')}/aj-{Uri.EscapeDataString(id)}.htm";

        return new AutolifeLot
        {
            ExternalId = id,
            LotNumber = values.GetValueOrDefault("c") ?? "",
            Auction = values.GetValueOrDefault("d") ?? "",
            AuctionDate = values.GetValueOrDefault("e") ?? "",
            Year = ParseInt(values.GetValueOrDefault("g")),
            ModelCode = values.GetValueOrDefault("j"),
            Grade = values.GetValueOrDefault("l"),
            Transmission = values.GetValueOrDefault("k"),
            EngineCc = ParseInt(values.GetValueOrDefault("h")),
            PowerHp = ParseInt(values.GetValueOrDefault("i")),
            MileageKm = ParseInt(values.GetValueOrDefault("q")) is > 0 ? ParseInt(values.GetValueOrDefault("q")) : null,
            Color = values.GetValueOrDefault("w"),
            Drive = values.GetValueOrDefault("n"),
            StartPriceJpy = ParsePrice(values.GetValueOrDefault("s")),
            FinishPriceJpy = ParsePrice(values.GetValueOrDefault("t")),
            AveragePriceJpy = ParsePrice(values.GetValueOrDefault("o")),
            PhotoUrl = string.IsNullOrWhiteSpace(photo) ? null : $"https://7.tru.ru/imgs/{photo}",
            DetailUrl = detailUrl,
            Status = values.GetValueOrDefault("v")
        };
    }

    private static Dictionary<string, string> ParseObject(string objectText)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (Match match in Regex.Matches(
                     objectText,
                     @"([A-Za-z0-9_]+)\s*:\s*(""(?:\\.|[^""\\])*""|[^,}]+)",
                     RegexOptions.CultureInvariant))
        {
            var key = match.Groups[1].Value;
            var value = match.Groups[2].Value.Trim();

            if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            {
                value = value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
            }

            values[key] = value;
        }

        return values;
    }

    private static List<string> ParseObjects(string body)
    {
        var result = new List<string>();
        var depth = 0;
        var start = -1;
        var inString = false;
        var escaped = false;

        for (var index = 0; index < body.Length; index++)
        {
            var ch = body[index];

            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (ch == '"')
            {
                inString = true;
                continue;
            }

            if (ch == '{')
            {
                if (depth == 0)
                {
                    start = index;
                }

                depth++;
            }
            else if (ch == '}')
            {
                depth--;
                if (depth == 0 && start >= 0)
                {
                    result.Add(body[start..(index + 1)]);
                    start = -1;
                }
            }
        }

        return result;
    }

    private static string? ExtractBalanced(string text, string marker)
    {
        var start = text.IndexOf(marker, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += marker.Length;
        var depth = 1;
        var inString = false;
        var escaped = false;

        for (var index = start; index < text.Length; index++)
        {
            var ch = text[index];

            if (inString)
            {
                if (escaped)
                {
                    escaped = false;
                }
                else if (ch == '\\')
                {
                    escaped = true;
                }
                else if (ch == '"')
                {
                    inString = false;
                }

                continue;
            }

            if (ch == '"')
            {
                inString = true;
                continue;
            }

            if (ch is '{' or '[')
            {
                depth++;
            }
            else if (ch is '}' or ']')
            {
                depth--;
                if (depth == 0)
                {
                    return text[start..index];
                }
            }
        }

        return null;
    }

    private static string? ExtractTextarea(string page, string id)
    {
        var match = Regex.Match(
            page,
            $@"<textarea[^>]*\bid={Regex.Escape(id)}\b[^>]*>(?<value>.*?)</textarea>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

        return match.Success ? WebUtility.HtmlDecode(match.Groups["value"].Value) : null;
    }

    private static string? GetAttribute(string tag, string name)
    {
        var match = Regex.Match(
            tag,
            $@"\b{Regex.Escape(name)}\s*=\s*(?:""(?<double>[^""]*)""|'(?<single>[^']*)'|(?<bare>[^\s>]+))",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        if (!match.Success)
        {
            return null;
        }

        return match.Groups["double"].Success
            ? match.Groups["double"].Value
            : match.Groups["single"].Success
                ? match.Groups["single"].Value
                : match.Groups["bare"].Value;
    }

    private static int? ParseInt(string? value)
    {
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
            ? result
            : null;
    }

    private static decimal? ParsePrice(string? value)
    {
        if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var result) || result <= 0)
        {
            return null;
        }

        // В ответе аукциона суммы приходят в тысячах иен.
        return result * 1000m;
    }

    private static string Decode(byte[] bytes)
    {
        try
        {
            return Encoding.GetEncoding(1251).GetString(bytes);
        }
        catch (NotSupportedException)
        {
            return Encoding.UTF8.GetString(bytes);
        }
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
