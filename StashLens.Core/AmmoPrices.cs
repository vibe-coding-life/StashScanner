using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using StashLens.Models;

namespace StashLens.Recognition;

public sealed record AmmoPrice(string Code, string Calibre, int RublesPerRound,
    DateTimeOffset RetrievedAt, string Source, string Kind);

/// <summary>Optional cached market estimates. Prices never determine KEEP/SELL.</summary>
public sealed class AmmoPrices
{
    public const string Endpoint = "https://api.tarkov.dev/graphql";
    public const string JsonEndpoint = "https://json.tarkov.dev/regular/items";
    public const string EnglishEndpoint = "https://json.tarkov.dev/regular/items_en";
    private readonly Dictionary<(string Code, string Calibre), AmmoPrice> _quotes;
    public int Count => _quotes.Count;
    public AmmoPrices(IEnumerable<AmmoPrice> quotes)
    {
        _quotes = new();
        foreach (var group in quotes.Where(q => q is not null && q.RublesPerRound > 0
            && !string.IsNullOrWhiteSpace(q.Code) && AmmoCatalog.Normalize(q.Code).Length > 0
            && !string.IsNullOrWhiteSpace(q.Calibre) && q.Source is Endpoint or JsonEndpoint
            && q.Kind == "24h market average")
            .GroupBy(q => (AmmoCatalog.Normalize(q.Code), q.Calibre)))
        {
            var latest = group.Max(q => q.RetrievedAt);
            var newest = group.Where(q => q.RetrievedAt == latest).ToArray();
            // A refresh must not arbitrarily choose between conflicting quotes.
            // Older, differently priced cache entries may legitimately be superseded.
            if (newest.Select(q => q.RublesPerRound).Distinct().Take(2).Count() == 1)
                _quotes.Add(group.Key, newest[0]);
        }
    }

    public static AmmoPrices Load(string path)
    {
        try { return new(File.Exists(path)
            ? JsonSerializer.Deserialize<AmmoPrice[]>(File.ReadAllText(path), HybridRecognizer.JsonOptions) ?? [] : []); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new([]); }
    }
    public string? Label(string? code, string? calibre, DateTimeOffset now)
    {
        if (code is null || calibre is null || !_quotes.TryGetValue((AmmoCatalog.Normalize(code), calibre), out var q)
            || now - q.RetrievedAt > TimeSpan.FromDays(7) || q.RetrievedAt - now > TimeSpan.FromMinutes(5)) return null;
        return $"~₽{q.RublesPerRound:N0}/rd";
    }
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(_quotes.Values.ToArray(), HybridRecognizer.JsonOptions));
        File.Move(temp, path, true);
    }
    public static async Task<AmmoPrices> FetchAsync(HttpClient client, CancellationToken cancellation)
    {
        const string query = "{ items(type: ammo) { shortName avg24hPrice properties { ... on ItemPropertiesAmmo { caliber } } } }";
        Exception graphqlFailure;
        try
        {
            using var response = await client.PostAsJsonAsync(Endpoint, new { query }, cancellation);
            response.EnsureSuccessStatusCode();
            string json = await response.Content.ReadAsStringAsync(cancellation);
            var prices = ParseResponse(json, DateTimeOffset.UtcNow);
            if (prices.Count == 0) throw new InvalidDataException("No supported GraphQL ammunition prices returned");
            return prices;
        }
        catch (Exception ex) when (IsRefreshFailure(ex, cancellation)) { graphqlFailure = ex; }

        cancellation.ThrowIfCancellationRequested();
        try
        {
            // Documented JSON API fallback; both responses are needed for exact
            // English names. https://tarkov.dev/api/ and its upstream producer:
            // the-hideout/tarkov-data-manager, 59bc50d9, update-item-cache.mjs.
            var payloads = await Task.WhenAll(GetJsonAsync(client, JsonEndpoint, cancellation),
                GetJsonAsync(client, EnglishEndpoint, cancellation));
            cancellation.ThrowIfCancellationRequested();
            var prices = ParseJsonResponse(payloads[0], payloads[1], DateTimeOffset.UtcNow);
            if (prices.Count == 0) throw new InvalidDataException("No supported JSON ammunition prices returned");
            return prices;
        }
        catch (Exception ex) when (IsRefreshFailure(ex, cancellation))
        {
            // Fetch never mutates the cache. The caller retains its existing
            // prices when both services fail or return unusable data.
            throw new HttpRequestException("Both tarkov.dev price services returned unavailable or invalid data",
                new AggregateException(graphqlFailure, ex));
        }
    }

    private static bool IsRefreshFailure(Exception error, CancellationToken cancellation)
        => error is HttpRequestException or IOException or InvalidDataException or JsonException
            || error is OperationCanceledException && !cancellation.IsCancellationRequested;

    private static async Task<string> GetJsonAsync(HttpClient client, string endpoint, CancellationToken cancellation)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellation);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellation);
    }

    public static AmmoPrices ParseResponse(string json, DateTimeOffset retrieved)
    {
        using var doc = JsonDocument.Parse(json);
        ValidateEnvelope(doc.RootElement);
        if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            throw new InvalidDataException("Price service returned no item data");
        var quotes = new List<AmmoPrice>();
        foreach (var item in items.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("avg24hPrice", out var price)
                || price.ValueKind != JsonValueKind.Number || !price.TryGetInt32(out int rubles) || rubles <= 0
                || !item.TryGetProperty("properties", out var props) || props.ValueKind != JsonValueKind.Object
                || !props.TryGetProperty("caliber", out var cal) || cal.ValueKind != JsonValueKind.String
                || !item.TryGetProperty("shortName", out var shortName) || shortName.ValueKind != JsonValueKind.String) continue;
            string? calibre = CanonicalCalibre(cal.GetString());
            string? code = shortName.GetString();
            // Exact short-name and explicit calibre lookup only. Unsupported
            // aliases and unknown calibres intentionally have no price label.
            if (calibre is not null && !string.IsNullOrWhiteSpace(code))
                quotes.Add(new(code, calibre, rubles, retrieved, Endpoint, "24h market average"));
        }
        return new(quotes);
    }

    public static AmmoPrices ParseJsonResponse(string itemsJson, string englishJson, DateTimeOffset retrieved)
    {
        using var itemDoc = JsonDocument.Parse(itemsJson);
        using var englishDoc = JsonDocument.Parse(englishJson);
        ValidateEnvelope(itemDoc.RootElement);
        ValidateEnvelope(englishDoc.RootElement);
        if (!itemDoc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object
            || !englishDoc.RootElement.TryGetProperty("data", out var english) || english.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("JSON price service returned an invalid item or translation dictionary");

        // Only known exact-name fields are localized; never execute remote JSONPath.
        var translations = new Dictionary<string, string>(StringComparer.Ordinal);
        var translationKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var entry in english.EnumerateObject())
        {
            if (!translationKeys.Add(entry.Name))
                throw new InvalidDataException("JSON price service returned duplicate translation keys");
            if (entry.Value.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(entry.Value.GetString()))
                translations.Add(entry.Name, entry.Value.GetString()!);
        }

        var ids = new HashSet<string>(StringComparer.Ordinal);
        var quotes = new List<AmmoPrice>();
        var identities = new Dictionary<(string Code, string Calibre), string>();
        var ambiguous = new HashSet<(string Code, string Calibre)>();
        foreach (var entry in items.EnumerateObject())
        {
            if (!ids.Add(entry.Name)) throw new InvalidDataException("JSON price service returned duplicate item IDs");
            var item = entry.Value;
            if (item.ValueKind != JsonValueKind.Object || !IsItemId(entry.Name)
                || !StringProperty(item, "id", out string? id) || id != entry.Name
                || !item.TryGetProperty("types", out var types) || types.ValueKind != JsonValueKind.Array
                || !types.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "ammo")
                || types.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "ammoBox")
                || !item.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object
                || !StringProperty(properties, "propertiesType", out string? propertyType) || propertyType != "ItemPropertiesAmmo"
                || !StringProperty(properties, "caliber", out string? rawCalibre)
                || !StringProperty(item, "shortName", out string? nameKey) || nameKey != id + " ShortName"
                || !translations.TryGetValue(nameKey, out string? code) || AmmoCatalog.Normalize(code).Length == 0
                || code.Length > 128 || code.EndsWith(" ShortName", StringComparison.Ordinal)
                || !item.TryGetProperty("avg24hPrice", out var price) || price.ValueKind != JsonValueKind.Number
                || !price.TryGetInt32(out int rubles) || rubles <= 0) continue;

            string? calibre = CanonicalCalibre(rawCalibre);
            if (calibre is null) continue;
            var identity = (AmmoCatalog.Normalize(code), calibre);
            if (identities.TryGetValue(identity, out string? previousId) && previousId != id)
                ambiguous.Add(identity); // Two different items cannot share one price identity.
            else identities.TryAdd(identity, id);
            quotes.Add(new(code, calibre, rubles, retrieved, JsonEndpoint, "24h market average"));
        }
        return new(quotes.Where(q => !ambiguous.Contains((AmmoCatalog.Normalize(q.Code), q.Calibre))));
    }

    private static void ValidateEnvelope(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Price service returned a non-object response");
        RejectDuplicateProperties(root);
        if (root.TryGetProperty("errors", out var errors)
            && (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() > 0))
            throw new InvalidDataException("Price service rejected its query");
    }

    private static void RejectDuplicateProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Price service returned duplicate JSON fields");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicateProperties(item);
    }

    private static bool StringProperty(JsonElement item, string name, out string? value)
    {
        value = null;
        if (!item.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString();
        return !string.IsNullOrWhiteSpace(value);
    }

    private static bool IsItemId(string value)
        => value.Length == 24 && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    public static string? CanonicalCalibre(string? value) => value switch
    {
        "Caliber556x45NATO" => "5.56x45", "Caliber545x39" => "5.45x39",
        "Caliber762x39" => "7.62x39", "Caliber762x51" => "7.62x51",
        "Caliber762x54R" => "7.62x54R", "Caliber762x35" => ".300 Blackout",
        "Caliber86x70" => ".338 Lapua", "Caliber1143x23ACP" => ".45 ACP",
        "Caliber46x30" => "4.6x30", "Caliber9x39" => "9x39",
        "Caliber9x19PARA" => "9x19", "Caliber366TKM" => ".366 TKM",
        "Caliber127x55" => "12.7x55", "Caliber12g" => "12 Gauge",
        "Caliber9x21" => "9x21", "Caliber762x25TT" => "7.62x25",
        "Caliber68x51" => "6.8x51", "Caliber9x18PM" => "9x18",
        _ => null
    };
}
