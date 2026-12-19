using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using DiAvto.ManagerSite.Features.Formatting;

namespace DiAvto.ManagerSite.Features.Marketplaces.Dongchedi;

/// <summary>
/// Клиент второй китайской площадки — Dongchedi (dongchedi.com, 懂车帝).
/// Использует публичные API мобильного шлюза api.dcarapi.com: они не требуют
/// подписи a_bogus и cookie браузера, в отличие от www.dongchedi.com.
/// Цены и подзаголовки в выдаче приходят шрифтовым шифром — декодируются DongchediFont.
/// </summary>
public sealed class DongchediClient : IMarketplaceClient
{
    private const string ApiBase = "https://api.dcarapi.com";
    private const string CommonQuery = "aid=1839&app_name=auto_web_pc";
    private const string CityAll = "全国";
    private const string PublicUrlTemplate = "https://www.dongchedi.com/usedcar/{0}";
    private const string ListReferer = "https://www.dongchedi.com/usedcar/x-x-x-x-x-x-x-x-x-x-x-x-x-x-x-x-x-x-x";

    private static readonly Regex MileageWanRegex = new(@"([0-9]+(?:\.[0-9]+)?)\s*万公里", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex MileageKmRegex = new(@"([0-9]+(?:\.[0-9]+)?)\s*公里", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex DigitsRegex = new(@"(\d+)", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<DongchediClient> _logger;
    private readonly ConcurrentDictionary<string, MarketplaceCarDetails> _detailsCache = new(StringComparer.Ordinal);

    public DongchediClient(
        IHttpClientFactory httpClientFactory,
        ILogger<DongchediClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    public string Key => "dongchedi";
    public string DisplayName => "Dongchedi · 懂车帝";

    public async Task<IReadOnlyList<MarketplaceBrand>> GetBrandsAsync(CancellationToken cancellationToken = default)
    {
        using var document = await GetJsonAsync(
            $"/motor/pc/car/brand/all_brand?{CommonQuery}",
            cancellationToken);
        var root = document.RootElement;
        var brands = new Dictionary<string, MarketplaceBrand>(StringComparer.Ordinal);
        var order = 0;

        if (root.TryGetProperty("data", out var data) &&
            data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("brand", out var groups) &&
            groups.ValueKind == JsonValueKind.Array)
        {
            foreach (var group in groups.EnumerateArray())
            {
                var type = GetInt(group, "type");
                if (type == 1000)
                {
                    // Заголовок буквы алфавита.
                    continue;
                }

                if (!group.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var id = GetString(info, "brand_id");
                var name = GetString(info, "brand_name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || brands.ContainsKey(id))
                {
                    continue;
                }

                brands[id] = new MarketplaceBrand(
                    id,
                    name.Trim(),
                    // В all_brand поле pinyin — это буква алфавита («A», «B»), а не транслитерация,
                    // поэтому в качестве латинского названия его использовать нельзя.
                    null,
                    NormalizeUrl(GetString(info, "image_url")),
                    ++order);
            }
        }

        return brands.Values.ToList();
    }

    public async Task<IReadOnlyList<MarketplaceSeries>> GetSeriesAsync(
        string brandExternalId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(brandExternalId))
        {
            return [];
        }

        using var document = await GetJsonAsync(
            $"/motor/pc/sh/sh_series_list?{CommonQuery}&brand_id={Uri.EscapeDataString(brandExternalId)}&sh_city_name={Uri.EscapeDataString(CityAll)}",
            cancellationToken);

        var result = new List<MarketplaceSeries>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in data.EnumerateArray())
            {
                var id = GetString(item, "series_id");
                var name = GetString(item, "series_name");
                if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name) || !seen.Add(id))
                {
                    continue;
                }

                result.Add(new MarketplaceSeries(
                    id,
                    name.Trim(),
                    null,
                    NormalizeUrl(GetString(item, "image_url")),
                    null));
            }
        }

        return result;
    }

    public async Task<MarketplaceSearchPage> SearchAsync(
        MarketplaceSearchQuery query,
        CancellationToken cancellationToken = default)
    {
        var pageIndex = Math.Max(1, query.PageIndex);
        var pageSize = Math.Clamp(query.PageSize, 1, 60);
        var fields = BuildSearchFields(query, pageIndex, pageSize);
        using var content = new FormUrlEncodedContent(fields);
        using var document = await SendJsonAsync(
            HttpMethod.Post,
            $"{ApiBase}/motor/pc/sh/sh_sku_list?{CommonQuery}",
            content,
            cancellationToken);

        var root = document.RootElement;
        EnsureSuccess(root, "sh_sku_list");

        var total = 0;
        var hasMore = false;
        var page = new MarketplaceSearchPage
        {
            PageIndex = pageIndex
        };

        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
        {
            total = GetInt(data, "total") ?? 0;
            hasMore = GetBool(data, "has_more");

            if (data.TryGetProperty("search_sh_sku_info_list", out var list) && list.ValueKind == JsonValueKind.Array)
            {
                foreach (var car in list.EnumerateArray())
                {
                    var item = ReadSearchItem(car);
                    if (item is not null)
                    {
                        page.Items.Add(item);
                    }
                }
            }
        }

        page.TotalCount = total;
        page.PageCount = total > 0
            ? Math.Max(1, (int)Math.Ceiling(total / (double)pageSize))
            : hasMore ? pageIndex + 1 : 1;

        // Фильтр по мощности: в выдаче Dongchedi мощности нет, поэтому догружаем
        // карточки для позиций страницы и отбрасываем неподходящие автомобили.
        var needPower = query.PowerHpFrom is > 0 || query.PowerHpTo is > 0;
        var toEnrich = page.Items
            .Where(x => (needPower && x.PowerHp is null) || x.PriceCny <= 0)
            .ToList();

        if (toEnrich.Count > 0)
        {
            await EnrichItemsAsync(toEnrich, cancellationToken);
        }

        if (needPower)
        {
            page.Items = page.Items
                .Where(x => x.PowerHp is > 0 &&
                            (query.PowerHpFrom is null || x.PowerHp >= query.PowerHpFrom) &&
                            (query.PowerHpTo is null || x.PowerHp <= query.PowerHpTo))
                .ToList();
        }

        return page;
    }

    public async Task<MarketplaceCarDetails> GetCarDetailsAsync(
        string externalId,
        CancellationToken cancellationToken = default)
    {
        if (_detailsCache.TryGetValue(externalId, out var cached))
        {
            return cached;
        }

        using var document = await GetJsonAsync(
            $"/motor/pc/sh/detail/major?{CommonQuery}&sku_id={Uri.EscapeDataString(externalId)}&city_name={Uri.EscapeDataString(CityAll)}",
            cancellationToken);

        var root = document.RootElement;
        EnsureSuccess(root, "detail/major");

        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException($"Dongchedi не вернул карточку автомобиля {externalId}.");
        }

        var details = ReadDetails(data, externalId);
        _detailsCache[externalId] = details;
        return details;
    }

    public async Task<MarketplaceHealth> CheckHealthAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var query = new MarketplaceSearchQuery
            {
                PageIndex = 1,
                PageSize = 5
            };

            using var content = new FormUrlEncodedContent(BuildSearchFields(query, 1, 5));
            using var document = await SendJsonAsync(
                HttpMethod.Post,
                $"{ApiBase}/motor/pc/sh/sh_sku_list?{CommonQuery}",
                content,
                cancellationToken);

            EnsureSuccess(document.RootElement, "sh_sku_list");
            var page = await SearchAsync(query, cancellationToken);
            return new MarketplaceHealth(
                page.Items.Count > 0,
                page.Items.Count > 0
                    ? $"API Dongchedi отвечает, объявлений в выдаче: {page.TotalCount:N0}."
                    : "API Dongchedi отвечает, но выдача пуста.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new MarketplaceHealth(false, ex.Message);
        }
    }

    private List<KeyValuePair<string, string>> BuildSearchFields(
        MarketplaceSearchQuery query,
        int pageIndex,
        int pageSize)
    {
        var fields = new List<KeyValuePair<string, string>>
        {
            new("sh_city_name", string.IsNullOrWhiteSpace(query.CityExternalId) ? CityAll : query.CityExternalId!),
            new("page", pageIndex.ToString(CultureInfo.InvariantCulture)),
            new("limit", pageSize.ToString(CultureInfo.InvariantCulture))
        };

        if (!string.IsNullOrWhiteSpace(query.BrandExternalId))
        {
            fields.Add(new("brand", query.BrandExternalId));
        }

        if (!string.IsNullOrWhiteSpace(query.SeriesExternalId))
        {
            fields.Add(new("series_ids", query.SeriesExternalId!));
        }

        if (query.Sort != MarketplaceSort.Relevance)
        {
            fields.Add(new("sort_type", query.Sort == MarketplaceSort.PriceAscending ? "1" : "2"));
        }

        if (query.PriceFromCny is > 0 || query.PriceToCny is > 0)
        {
            // Цена в фильтре Dongchedi — в 万 юаней.
            var from = query.PriceFromCny is > 0
                ? Math.Floor(query.PriceFromCny.Value / 10_000m).ToString("0", CultureInfo.InvariantCulture)
                : "0";
            var to = query.PriceToCny is > 0
                ? Math.Ceiling(query.PriceToCny.Value / 10_000m).ToString("0", CultureInfo.InvariantCulture)
                : "9999";
            fields.Add(new("price", $"{from},{to}"));
        }

        if (query.MileageMaxKm is > 0)
        {
            // Пробег в фильтре — в 万 км.
            var maxWan = (query.MileageMaxKm.Value / 10_000m).ToString("0.##", CultureInfo.InvariantCulture);
            fields.Add(new("mileage_range", $"0,{maxWan}"));
        }

        if (query.YearFrom is not null || query.YearTo is not null)
        {
            var currentYear = DateTime.Now.Year;
            var newest = query.YearTo ?? currentYear;
            var oldest = query.YearFrom ?? newest - 30;
            var minAge = Math.Max(0, currentYear - newest);
            var maxAge = Math.Max(minAge, currentYear - oldest);
            fields.Add(new("age_range", $"{minAge},{maxAge}"));
        }

        if (query.DisplacementFromL is > 0 || query.DisplacementToL is > 0)
        {
            var from = (query.DisplacementFromL ?? 0m).ToString("0.#", CultureInfo.InvariantCulture);
            var to = (query.DisplacementToL ?? 10m).ToString("0.#", CultureInfo.InvariantCulture);
            fields.Add(new("capacity_l", $"{from},{to}"));
        }

        if (query.Gearbox is 1 or 2)
        {
            fields.Add(new("gearbox_type", query.Gearbox.Value.ToString(CultureInfo.InvariantCulture)));
        }

        if (query.FuelType is > 0)
        {
            var fuel = query.FuelType.Value switch
            {
                1 => "1", // бензин
                2 => "2", // дизель
                3 => "3", // гибрид
                5 => "6", // PHEV
                6 => "5", // EREV
                7 => "4", // электро
                _ => null
            };
            if (fuel is not null)
            {
                fields.Add(new("fuel_form", fuel));
            }
        }

        if (query.Powertrain is 1 or 2 or 3)
        {
            fields.Add(new("driven_form", query.Powertrain.Value.ToString(CultureInfo.InvariantCulture)));
        }

        if (query.Seats is > 0)
        {
            fields.Add(new("seat_count", query.Seats == 99 ? "-1" : query.Seats.Value.ToString(CultureInfo.InvariantCulture)));
        }

        return fields;
    }

    private static MarketplaceSearchItem? ReadSearchItem(JsonElement car)
    {
        var id = GetString(car, "sku_id");
        var title = GetString(car, "title");
        if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(title))
        {
            return null;
        }

        var priceText = DongchediFont.Decode(GetString(car, "sh_price"));
        var priceCny = ParseWanPrice(priceText) ?? 0m;
        var subTitle = DongchediFont.Decode(GetString(car, "sub_title"));
        var (subYear, subMileage) = ParseSubTitle(subTitle);
        var image = NormalizeUrl(GetString(car, "image"));

        return new MarketplaceSearchItem
        {
            ExternalId = id,
            Title = title.Trim(),
            BrandName = NullIfWhiteSpace(GetString(car, "brand_name")),
            SeriesName = NullIfWhiteSpace(GetString(car, "series_name")),
            SpecName = NullIfWhiteSpace(GetString(car, "car_name")),
            // Валюта источника — юань; цена уже полная (не в 万).
            PriceCny = priceCny,
            Year = GetInt(car, "car_year") ?? subYear,
            MileageKm = subMileage,
            // Название города в выдаче иногда тоже зашифровано шрифтом; если глиф
            // неизвестен, оставляем null — точный город подтянется из карточки.
            CityName = DongchediFont.Decode(NullIfWhiteSpace(GetString(car, "car_source_city_name"))),
            ImageUrl = image,
            PhotoCount = image is null ? 0 : 1,
            DealerId = NullIfWhiteSpace(GetString(car, "shop_id")),
            IsNewEnergy = (GetInt(car, "fuel_form") ?? 0) is 4 or 5 or 6,
            PowerHp = null,
            PublicUrl = string.Format(CultureInfo.InvariantCulture, PublicUrlTemplate, id)
        };
    }

    private async Task EnrichItemsAsync(List<MarketplaceSearchItem> items, CancellationToken cancellationToken)
    {
        using var semaphore = new SemaphoreSlim(8);
        var tasks = items.Select(async item =>
        {
            await semaphore.WaitAsync(cancellationToken);
            try
            {
                var details = await GetCarDetailsAsync(item.ExternalId, cancellationToken);
                if (details.PowerHp is > 0)
                {
                    item.PowerHp = details.PowerHp;
                }

                if (item.PriceCny <= 0m && details.PriceCny > 0m)
                {
                    item.PriceCny = details.PriceCny;
                }

                if (item.MileageKm is null && details.MileageKm is not null)
                {
                    item.MileageKm = details.MileageKm;
                }

                if (item.Year is null && details.Year is not null)
                {
                    item.Year = details.Year;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Dongchedi: не удалось уточнить параметры автомобиля {SkuId}.", item.ExternalId);
            }
            finally
            {
                semaphore.Release();
            }
        });

        await Task.WhenAll(tasks);
    }

    private MarketplaceCarDetails ReadDetails(JsonElement data, string externalId)
    {
        var carInfo = TryGetObject(data, "car_info");
        var overview = TryGetObject(data, "car_config_overview");
        var power = TryGetObject(overview, "power");
        var manipulation = TryGetObject(overview, "manipulation");
        var shop = TryGetObject(data, "shop_info");
        var importantText = GetString(data, "important_text") ?? string.Empty;
        var otherParams = ReadOtherParams(data);

        var title = NullIfWhiteSpace(GetString(data, "title")) ??
                    NullIfWhiteSpace(GetString(carInfo, "car_name")) ??
                    $"Dongchedi {externalId}";

        var price = FromFen(GetDecimal(data, "source_sh_price"));
        if (price <= 0m)
        {
            price = ParseWanPrice(DongchediFont.Decode(GetString(data, "sh_price"))) ?? 0m;
        }

        var guidance = FromFen(GetDecimal(data, "source_offical_price"));
        if (guidance <= 0m)
        {
            guidance = ParseWanPrice(GetString(data, "offical_price")) ?? 0m;
        }

        var mileage = ParseMileageFromText(importantText);
        var year = GetInt(carInfo, "year") ?? ParseYear(importantText);
        var fuelRaw = GetString(power, "fuel_form");
        if (string.IsNullOrWhiteSpace(fuelRaw))
        {
            fuelRaw = otherParams.GetValueOrDefault("燃料形式");
        }
        var fuel = TranslateFuel(fuelRaw);
        var isElectric = fuel == "Электро";
        var isNewEnergy = isElectric || fuel is "Гибрид" or "PHEV" or "EREV";

        var photos = ReadPhotos(data, carInfo);
        var mainImage = photos.FirstOrDefault() ?? NormalizeUrl(GetString(carInfo, "cover_url"));
        var city = NullIfWhiteSpace(GetString(shop, "city_name")) ?? ParseCityFromImportantText(importantText);

        return new MarketplaceCarDetails
        {
            ExternalId = externalId,
            Title = title,
            BrandName = NullIfWhiteSpace(GetString(carInfo, "brand_name")),
            SeriesName = NullIfWhiteSpace(GetString(carInfo, "series_name")),
            SpecName = NullIfWhiteSpace(GetString(carInfo, "car_name")),
            PriceCny = price,
            GuidancePriceCny = guidance > 0m ? guidance : null,
            Year = year,
            FirstRegistration = otherParams.GetValueOrDefault("上牌时间") ??
                               (year is not null ? $"{year}年" : null),
            MileageKm = mileage,
            CityName = city,
            Displacement = NullIfWhiteSpace(GetString(power, "capacity")) ?? otherParams.GetValueOrDefault("排量"),
            Gearbox = TranslateGearbox(GetString(power, "gearbox_description") ?? otherParams.GetValueOrDefault("变速箱")),
            FuelType = fuel,
            EmissionStandard = otherParams.GetValueOrDefault("环保标准"),
            Color = otherParams.GetValueOrDefault("车身颜色"),
            TransferCount = ParseDigits(otherParams.GetValueOrDefault("过户次数")),
            BodyType = null,
            BodyStyle = TranslateDrive(GetString(manipulation, "driver_form") ?? otherParams.GetValueOrDefault("驱动方式")),
            DriveType = TranslateDrive(GetString(manipulation, "driver_form") ?? otherParams.GetValueOrDefault("驱动方式")),
            ImageUrl = mainImage,
            PhotoCount = photos.Count > 0 ? photos.Count : GetInt(carInfo, "photo_count") ?? 0,
            DealerId = NullIfWhiteSpace(GetString(shop, "shop_id")) ?? GetString(data, "shop_id"),
            DealerName = NullIfWhiteSpace(GetString(shop, "shop_name")),
            PublicUrl = string.Format(CultureInfo.InvariantCulture, PublicUrlTemplate, externalId),
            Description = NullIfWhiteSpace(GetString(data, "sh_car_desc")),
            IsNewEnergy = isNewEnergy,
            PowerHp = ParsePowerHp(GetString(power, "horsepower")) ?? NullIfZero(CarSpecsParser.ParsePowerHp(title)),
            PublishedAtText = null,
            Photos = photos,
            RawJson = data.GetRawText()
        };
    }

    private static Dictionary<string, string> ReadOtherParams(JsonElement data)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (!data.TryGetProperty("other_params", out var array) || array.ValueKind != JsonValueKind.Array)
        {
            return result;
        }

        foreach (var item in array.EnumerateArray())
        {
            var name = GetString(item, "name");
            var value = GetString(item, "value");
            if (!string.IsNullOrWhiteSpace(name) && !string.IsNullOrWhiteSpace(value) && value != "--")
            {
                result[name.Trim()] = value.Trim();
            }
        }

        return result;
    }

    private static List<string> ReadPhotos(JsonElement data, JsonElement? carInfo)
    {
        var photos = new List<string>();
        if (data.TryGetProperty("head_images", out var array) && array.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in array.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var url = NormalizeUrl(item.GetString());
                if (!string.IsNullOrWhiteSpace(url) && !photos.Contains(url, StringComparer.Ordinal))
                {
                    photos.Add(url);
                }
            }
        }

        var cover = NormalizeUrl(GetString(carInfo, "cover_url"));
        if (!string.IsNullOrWhiteSpace(cover) && !photos.Contains(cover, StringComparer.Ordinal))
        {
            photos.Insert(0, cover);
        }

        return photos;
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken cancellationToken)
    {
        return await SendJsonAsync(HttpMethod.Get, ApiBase + url, null, cancellationToken);
    }

    private async Task<JsonDocument> SendJsonAsync(
        HttpMethod method,
        string url,
        HttpContent? content,
        CancellationToken cancellationToken)
    {
        var client = _httpClientFactory.CreateClient("dongchedi");
        using var request = new HttpRequestMessage(method, url) { Content = content };
        request.Headers.Referrer = new Uri(ListReferer);
        if (method == HttpMethod.Post)
        {
            request.Headers.TryAddWithoutValidation("Origin", "https://www.dongchedi.com");
        }

        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        text = text.TrimStart('\uFEFF');
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException("Dongchedi вернул пустой ответ.");
        }

        return JsonDocument.Parse(text);
    }

    private static void EnsureSuccess(JsonElement root, string operation)
    {
        if (root.TryGetProperty("status", out var status) &&
            status.ValueKind == JsonValueKind.Number &&
            status.GetInt32() != 0)
        {
            var message = GetString(root, "message") ?? "неизвестная ошибка";
            throw new InvalidOperationException($"Dongchedi ({operation}): {message}");
        }
    }

    private static decimal FromFen(decimal? fen)
    {
        // В detail/major цены приходят в фэнях (1/100 юаня).
        return fen is > 0 ? decimal.Round(fen.Value / 100m, 2, MidpointRounding.AwayFromZero) : 0m;
    }

    private static decimal? ParseWanPrice(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var normalized = text.Replace("万", "", StringComparison.Ordinal).Trim();
        return decimal.TryParse(normalized, NumberStyles.Number, CultureInfo.InvariantCulture, out var wan) && wan > 0m
            ? decimal.Round(wan * 10_000m, 2, MidpointRounding.AwayFromZero)
            : null;
    }

    private static (int? Year, int? MileageKm) ParseSubTitle(string? subTitle)
    {
        if (string.IsNullOrWhiteSpace(subTitle))
        {
            return (null, null);
        }

        var parts = subTitle.Split('|', StringSplitOptions.TrimEntries);
        int? year = null;
        int? mileage = null;

        foreach (var part in parts)
        {
            if (part.Contains('年') && year is null)
            {
                var match = Regex.Match(part, @"(\d{4})\s*年", RegexOptions.CultureInvariant);
                if (match.Success && int.TryParse(match.Groups[1].Value, out var parsedYear))
                {
                    year = parsedYear;
                }
            }

            var km = ParseMileageFromText(part);
            if (km is not null)
            {
                mileage = km;
            }
        }

        return (year, mileage);
    }

    private static int? ParseMileageFromText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var wan = MileageWanRegex.Match(text);
        if (wan.Success &&
            decimal.TryParse(wan.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var wanValue))
        {
            return (int)Math.Round(wanValue * 10_000m, MidpointRounding.AwayFromZero);
        }

        var km = MileageKmRegex.Match(text);
        if (km.Success &&
            decimal.TryParse(km.Groups[1].Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var kmValue))
        {
            return (int)Math.Round(kmValue, MidpointRounding.AwayFromZero);
        }

        return null;
    }

    private static int? ParseYear(string? text)
    {
        var match = Regex.Match(text ?? string.Empty, @"(\d{4})\s*年", RegexOptions.CultureInvariant);
        return match.Success && int.TryParse(match.Groups[1].Value, out var year) ? year : null;
    }

    private static string? ParseCityFromImportantText(string text)
    {
        var parts = text.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length < 3)
        {
            return null;
        }

        return NullIfWhiteSpace(parts[2].Replace("车源", "", StringComparison.Ordinal));
    }

    private static int? ParsePowerHp(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = DigitsRegex.Match(value);
        return digits.Success && int.TryParse(digits.Groups[1].Value, out var hp) && hp > 0 ? hp : null;
    }

    private static int? ParseDigits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var digits = DigitsRegex.Match(value);
        return digits.Success && int.TryParse(digits.Groups[1].Value, out var number) ? number : null;
    }

    private static string? TranslateFuel(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Contains("插电", StringComparison.Ordinal) || text.Contains("PHEV", StringComparison.OrdinalIgnoreCase)) return "PHEV";
        if (text.Contains("增程", StringComparison.Ordinal) || text.Contains("EREV", StringComparison.OrdinalIgnoreCase)) return "EREV";
        if (text.Contains("纯电", StringComparison.Ordinal) || text.Contains("电动", StringComparison.Ordinal) || text.Contains("EV", StringComparison.OrdinalIgnoreCase)) return "Электро";
        if (text.Contains("混", StringComparison.Ordinal) || text.Contains("HYBRID", StringComparison.OrdinalIgnoreCase)) return "Гибрид";
        if (text.Contains("柴油", StringComparison.Ordinal) || text.Contains("DIESEL", StringComparison.OrdinalIgnoreCase)) return "Дизель";
        if (text.Contains("汽油", StringComparison.Ordinal) || text.Contains(" petrol", StringComparison.OrdinalIgnoreCase) || text.Contains("GASOLINE", StringComparison.OrdinalIgnoreCase)) return "Бензин";
        return text;
    }

    private static string? TranslateGearbox(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Contains("手动", StringComparison.Ordinal)) return "Механика";
        if (text.Contains("双离合", StringComparison.Ordinal)) return "Робот";
        if (text.Contains("无级", StringComparison.Ordinal) || text.Contains("CVT", StringComparison.OrdinalIgnoreCase)) return "Вариатор";
        if (text.Contains("单速", StringComparison.Ordinal) || text.Contains("固定齿比", StringComparison.Ordinal)) return "Редуктор";
        if (text.Contains("手自一体", StringComparison.Ordinal) || text.Contains("自动", StringComparison.Ordinal)) return "Автомат";
        return text;
    }

    private static string? TranslateDrive(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Contains("四驱", StringComparison.Ordinal) || text.Contains("全轮", StringComparison.Ordinal)) return "4WD";
        if (text.Contains("后驱", StringComparison.Ordinal)) return "RWD";
        if (text.Contains("前驱", StringComparison.Ordinal)) return "2WD";
        return text;
    }

    private static JsonElement? TryGetObject(JsonElement? element, string property)
    {
        if (element is not { } value || value.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        return value.TryGetProperty(property, out var child) && child.ValueKind == JsonValueKind.Object
            ? child
            : null;
    }

    private static JsonElement? TryGetObject(JsonElement element, string property)
    {
        return element.ValueKind == JsonValueKind.Object &&
               element.TryGetProperty(property, out var child) &&
               child.ValueKind == JsonValueKind.Object
            ? child
            : null;
    }

    private static string? GetString(JsonElement? element, string property)
    {
        return element is { } value ? GetString(value, property) : null;
    }

    private static string? GetString(JsonElement element, string property)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(property, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "1",
            JsonValueKind.False => "0",
            _ => null
        };
    }

    private static int? GetInt(JsonElement? element, string property)
    {
        return element is { } value ? GetInt(value, property) : null;
    }

    private static int? GetInt(JsonElement element, string property)
    {
        var text = GetString(element, property);
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
        {
            return integer;
        }

        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number)
            ? (int)Math.Round(number, MidpointRounding.AwayFromZero)
            : null;
    }

    private static decimal? GetDecimal(JsonElement? element, string property)
    {
        if (element is not { } value)
        {
            return null;
        }

        return GetDecimal(value, property);
    }

    private static decimal? GetDecimal(JsonElement element, string property)
    {
        var text = GetString(element, property);
        return decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var result) ? result : null;
    }

    private static bool GetBool(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
        {
            return false;
        }

        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.Number => value.TryGetInt32(out var number) && number != 0,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) && parsed,
            _ => false
        };
    }

    private static string? NullIfWhiteSpace(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static int? NullIfZero(int value) => value > 0 ? value : null;

    private static string? NormalizeUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return null;
        }

        url = url.Trim();
        if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
        {
            return "https://" + url[7..];
        }

        return url;
    }
}

/// <summary>
/// Декодер шрифтового шифра Dongchedi. Цифры и служебные иероглифы в полях
/// sh_price / official_price / sub_title закодированы символами области private use.
/// Карта соответствует актуальным шрифтам pORE5nVm2QTpLQtk и G28BNCvDx6IvixLE;
/// оба шрифта используют одинаковые коды цифр.
/// </summary>
public static class DongchediFont
{
    private static readonly Dictionary<char, char> Glyphs = new()
    {
        ['\uE439'] = '0',
        ['\uE54C'] = '1',
        ['\uE463'] = '2',
        ['\uE49D'] = '3',
        ['\uE41D'] = '4',
        ['\uE411'] = '5',
        ['\uE534'] = '6',
        ['\uE3EB'] = '7',
        ['\uE4E3'] = '8',
        ['\uE45D'] = '9',
        ['\uE40A'] = '万',
        ['\uE525'] = '年',
        ['\uE492'] = '公',
        ['\uE4A8'] = '里'
    };

    public static string? Decode(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        var chars = text.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            var ch = chars[i];
            if (ch is >= '\uE000' and <= '\uF8FF')
            {
                if (!Glyphs.TryGetValue(ch, out var replacement))
                {
                    // Неизвестный глиф (например, после смены шрифта) — не отдаём мусор.
                    return null;
                }

                chars[i] = replacement;
            }
        }

        return new string(chars);
    }
}
