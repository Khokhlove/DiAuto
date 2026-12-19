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
/// поэтому клиент выполняет вход (валидация m?name=login + POST /set)
/// и сохраняет cookie ajuser.
/// </summary>
public sealed class AutolifeClient : IMarketplaceClient, IDisposable
{
    private const string FormUrl = "aj_neo?file=loader";

    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly CookieContainer SharedCookies = new();
    private static string? _pageCache;
    private static DateTime _pageCachedAt;
    private static DateTime _loginAttemptedAt = DateTime.MinValue;
    private static bool _loginSucceeded;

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
            if (string.IsNullOrWhiteSpace(name) ||
                name.Contains("Не указано", StringComparison.Ordinal) ||
                name.Equals("Любая", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Any", StringComparison.OrdinalIgnoreCase))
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
                name,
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
        await GetPageAsync(false, cancellationToken);

        var fields = BuildSearchFields(query);
        using var content = BuildMultipartForm(fields);
        var url = $"{BaseUrl}/aj_neo?file=loader&ajx={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}-form";
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        request.Headers.Referrer = new Uri($"{BaseUrl}/japan");
        request.Headers.Add("Origin", BaseUrl);

        using var response = await _http.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var text = Decode(bytes);

        if (text.Contains("Reload page", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException("Autolife отклонил параметры поиска. Проверьте вход и выбранную модель.");
        }

        // Ответ приходит как JS-строка tpl_poisk с экранированными кавычками.
        // Снимаем экранирование, чтобы разобрать вложенный объект data.
        var normalized = text
            .Replace("\\\"", "\"")
            .Replace("\\'", "'")
            .Replace("\\\\", "\\");

        var dataStart = normalized.IndexOf("var data", StringComparison.Ordinal);
        if (dataStart >= 0)
        {
            normalized = normalized[dataStart..];
        }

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
            IsGuest = navi.GetValueOrDefault("is_user") == "0" || !_loginSucceeded && navi.GetValueOrDefault("is_user") is null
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
                // Валюта источника — японская иена; историческое имя свойства оставлено для совместимости.
                PriceCny = lot.PriceJpy ?? 0m,
                Year = lot.Year,
                MileageKm = lot.MileageKm,
                CityName = lot.Auction,
                ImageUrl = lot.PhotoUrl,
                PhotoCount = string.IsNullOrWhiteSpace(lot.PhotoUrl) ? 0 : 1,
                Displacement = lot.EngineCc is > 0
                    ? (lot.EngineCc.Value / 1000m).ToString("0.0", CultureInfo.InvariantCulture)
                    : null,
                PowerHp = lot.PowerHp,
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
            var authText = _loginSucceeded ? "вход выполнен, цены доступны." : "гостевой режим, цены могут быть скрыты.";
            return new MarketplaceHealth(
                !string.IsNullOrWhiteSpace(brands),
                string.IsNullOrWhiteSpace(brands)
                    ? "Страница открылась, но список марок не найден."
                    : $"Autolife отвечает, список марок получен; {authText}");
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

        await Gate.WaitAsync(cancellationToken);
        try
        {
            if (!force && _pageCache is not null && DateTime.UtcNow - _pageCachedAt < TimeSpan.FromMinutes(10))
            {
                return _pageCache;
            }

            await EnsureLoginAsync(cancellationToken);

            var bytes = await _http.GetByteArrayAsync($"{BaseUrl}/japan", cancellationToken);
            _pageCache = Decode(bytes);
            _pageCachedAt = DateTime.UtcNow;
            return _pageCache;
        }
        finally
        {
            Gate.Release();
        }
    }

    private async Task EnsureLoginAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(_options.Login) || string.IsNullOrWhiteSpace(_options.Password))
        {
            return;
        }

        if (_loginAttemptedAt != DateTime.MinValue &&
            DateTime.UtcNow - _loginAttemptedAt < TimeSpan.FromMinutes(5))
        {
            return;
        }

        _loginAttemptedAt = DateTime.UtcNow;
        _loginSucceeded = false;

        try
        {
            // Прогреваем сессию: сайт выдаёт aj_geo и другие cookie.
            using (await _http.GetAsync($"{BaseUrl}/japan", cancellationToken))
            {
            }

            var formBody = BuildLoginBody(_options.Login!, _options.Password!);

            // Сначала AJAX-валидация формы входа (m?name=login&file=xloader),
            // как это делает кнопка «Вход» в браузере.
            using (var validateRequest = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/m?name=login&file=xloader"))
            {
                validateRequest.Content = new StringContent(formBody, Encoding.ASCII, "application/x-www-form-urlencoded");
                validateRequest.Headers.Referrer = new Uri($"{BaseUrl}/japan");
                validateRequest.Headers.Add("Origin", BaseUrl);
                validateRequest.Headers.Add("X-Requested-With", "XMLHttpRequest");

                using var validateResponse = await _http.SendAsync(validateRequest, cancellationToken);
                validateResponse.EnsureSuccessStatusCode();
                var validateText = Decode(await validateResponse.Content.ReadAsByteArrayAsync(cancellationToken));
                var validated = Regex.IsMatch(validateText, @"['""]q['""]\s*:\s*['""]1['""]", RegexOptions.CultureInvariant);
                if (!validated)
                {
                    _logger.LogWarning("Autolife: сервер не подтвердил логин ({Response}).", Flatten(validateText));
                    return;
                }
            }

            // Затем отправляем форму на /set — сервер выставляет HttpOnly-cookie ajuser.
            using (var loginRequest = new HttpRequestMessage(HttpMethod.Post, $"{BaseUrl}/set"))
            {
                loginRequest.Content = new StringContent(formBody, Encoding.ASCII, "application/x-www-form-urlencoded");
                loginRequest.Headers.Referrer = new Uri($"{BaseUrl}/japan");
                loginRequest.Headers.Add("Origin", BaseUrl);

                using var loginResponse = await _http.SendAsync(loginRequest, cancellationToken);
                loginResponse.EnsureSuccessStatusCode();
                await loginResponse.Content.ReadAsByteArrayAsync(cancellationToken);
            }

            var cookies = SharedCookies.GetCookies(new Uri(BaseUrl));
            _loginSucceeded = cookies["ajuser"] is not null && !string.IsNullOrWhiteSpace(cookies["ajuser"]?.Value);
            _pageCache = null;
            _logger.LogInformation("Autolife: вход выполнен, цены доступны ({Success}).", _loginSucceeded);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _loginSucceeded = false;
            _logger.LogWarning(ex, "Autolife: не удалось выполнить вход, работаем в гостевом режиме.");
        }
    }

    private static string BuildLoginBody(string login, string password)
    {
        // Сайт в windows-1251: логин «Иван2222» нужно передавать в cp1251, иначе сервер отвечает «логин неверный».
        return $"username={Cp1251UrlEncode(login)}&password={Cp1251UrlEncode(password)}&is_login=1&ref=aj_neo";
    }

    private static string Cp1251UrlEncode(string value)
    {
        var bytes = Cp1251.GetBytes(value);
        var builder = new StringBuilder(bytes.Length * 3);
        foreach (var b in bytes)
        {
            if ((b >= 'A' && b <= 'Z') || (b >= 'a' && b <= 'z') || (b >= '0' && b <= '9') ||
                b is (byte)'-' or (byte)'_' or (byte)'.' or (byte)'~')
            {
                builder.Append((char)b);
            }
            else
            {
                builder.Append('%').Append(b.ToString("X2", CultureInfo.InvariantCulture));
            }
        }

        return builder.ToString();
    }

    private static Encoding Cp1251
    {
        get
        {
            try
            {
                return Encoding.GetEncoding(1251);
            }
            catch (NotSupportedException)
            {
                return Encoding.Latin1;
            }
        }
    }

    private static Dictionary<string, string> BuildSearchFields(AutolifeSearchQuery query)
    {
        // Полный набор полей формы #poisk: сервер проверяет наличие скрытых полей
        // и отвечает «Reload page. Press [F5]», если набор неполный.
        return new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["url_loader"] = FormUrl,
            ["page"] = Math.Max(1, query.Page).ToString(CultureInfo.InvariantCulture),
            ["sort_ord"] = "",
            ["url_luboy"] = "",
            ["url_lubaya"] = "",
            ["lose_time_here_buT_not_buy_servlce_for_100_usd_monthly_here_http_avto_jp"] = "http://avto.jp/specification.html",
            ["tpl"] = "",
            ["edit_post"] = "",
            ["is_stat"] = "",
            ["vendor"] = query.BrandId,
            // Пустая модель = все модели. Значение «Любая» в cp1251 сервер обрабатывает нестабильно.
            ["model"] = string.IsNullOrWhiteSpace(query.Model) ? "" : query.Model!.Trim(),
            ["bid"] = "",
            ["kuzov"] = "",
            ["rate"] = "",
            ["status"] = "",
            ["kpp_add"] = "",
            ["colour"] = "",
            ["auct_name"] = "",
            ["_day"] = "",
            ["_rate"] = "",
            ["_status"] = "",
            ["_kpp_add"] = "",
            ["_auct_name"] = "",
            ["list_size"] = Math.Clamp(query.PageSize, 1, 50).ToString(CultureInfo.InvariantCulture),
            ["_list_size"] = "",
            ["lhw"] = "",
            ["eqqp"] = "",
            ["stDt1"] = "",
            ["stDt2"] = "",
            ["sanction"] = "",
            ["year"] = query.YearFrom?.ToString(CultureInfo.InvariantCulture) ?? "",
            ["year2"] = query.YearTo?.ToString(CultureInfo.InvariantCulture) ?? "",
            // Пробег на сайте задаётся в тысячах километров.
            ["probeg"] = "",
            ["probeg2"] = query.MileageMaxKm is > 0
                ? Math.Round(query.MileageMaxKm.Value / 1000m, 0, MidpointRounding.AwayFromZero)
                    .ToString("0", CultureInfo.InvariantCulture)
                : "",
            ["eng_v"] = "",
            ["eng_v2"] = "",
            ["price_start"] = "",
            ["price_start2"] = "",
            ["price_finish"] = "",
            ["price_finish2"] = "",
            ["_year"] = "",
            ["_year2"] = "",
            ["_probeg"] = "",
            ["_probeg2"] = "",
            ["_eng_v"] = "",
            ["_eng_v2"] = "",
            ["_price_start"] = "",
            ["_price_start2"] = "",
            ["_price_finish"] = "",
            ["_price_finish2"] = ""
        };
    }

    private static MultipartFormDataContent BuildMultipartForm(IReadOnlyDictionary<string, string> fields)
    {
        var content = new MultipartFormDataContent();
        var encoding = Cp1251;
        foreach (var (key, value) in fields)
        {
            var part = new ByteArrayContent(encoding.GetBytes(value ?? string.Empty));
            part.Headers.TryAddWithoutValidation("Content-Disposition", $"form-data; name=\"{key}\"");
            content.Add(part);
        }

        return content;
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
            Title = WebUtility.HtmlDecode(values.GetValueOrDefault("b") ?? "").Trim(),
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
            Status = WebUtility.HtmlDecode(values.GetValueOrDefault("v") ?? "")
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
            $@"<textarea[^>]*\bid\s*=\s*[""']?{Regex.Escape(id)}[""']?[^>]*>(?<value>.*?)</textarea>",
            RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

        return match.Success ? WebUtility.HtmlDecode(match.Groups["value"].Value) : null;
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

        // В ответе аукциона суммы уже в полных иенах (например, 3188000 = 3 188 000 ¥).
        return result;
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

    private static string Flatten(string text)
    {
        return Regex.Replace(text, @"\s+", " ").Trim();
    }

    public void Dispose()
    {
        _http.Dispose();
    }
}
