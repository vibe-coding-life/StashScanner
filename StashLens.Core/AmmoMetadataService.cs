using System.Net.Http;
using System.Text;
using System.Text.Json;
using StashLens.Models;

namespace StashLens.Recognition;

/// <summary>A validated PvP item registry. RetrievedAt is retrieval time, never an asserted game-version timestamp.</summary>
public sealed record AmmoMetadataSnapshot(IReadOnlyList<VerifiedAmmoItem> Items, DateTimeOffset RetrievedAt,
    string Source, bool FromCache, bool IsStale, IReadOnlyList<string> Diagnostics,
    IReadOnlyList<VerifiedAmmoItem>? Packs = null)
{
    public IEnumerable<VerifiedAmmoItem> VisualItems => Items.Concat(Packs ?? []);
}

/// <summary>Retrieves independent item-ID, English identity and penetration metadata; never edits the starter table.</summary>
public sealed class AmmoMetadataService(HttpClient client, TimeSpan? freshness = null)
{
    public const string ItemsEndpoint = "https://json.tarkov.dev/regular/items";
    public const string EnglishEndpoint = "https://json.tarkov.dev/regular/items_en";
    public const string Source = ItemsEndpoint + " + " + EnglishEndpoint;
    public static readonly TimeSpan DefaultFreshness = TimeSpan.FromHours(24);
    private const int ItemsByteLimit = 64 * 1024 * 1024;
    private const int EnglishByteLimit = 16 * 1024 * 1024;
    private const int CacheByteLimit = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions CacheOptions = new() { PropertyNameCaseInsensitive = false };
    private readonly TimeSpan _freshness = ValidFreshness(freshness);

    /// <summary>Uses a fresh cache; a failed refresh retains validated older metadata and explicitly marks its age.</summary>
    public async Task<AmmoMetadataSnapshot> GetCurrentAsync(string cachePath, CancellationToken cancellation, bool forceRefresh = false)
    {
        cancellation.ThrowIfCancellationRequested();
        var cached = LoadCache(cachePath, _freshness);
        if (cached.Items.Count > 0 && !cached.IsStale && !forceRefresh) return cached;

        try
        {
            // These independently fetched dictionaries must both validate before
            // any replacement can be published. Never execute remote JSONPath.
            var payloads = await Task.WhenAll(GetJsonAsync(ItemsEndpoint, ItemsByteLimit, cancellation),
                GetJsonAsync(EnglishEndpoint, EnglishByteLimit, cancellation));
            cancellation.ThrowIfCancellationRequested();
            var snapshot = ParseResponses(payloads[0], payloads[1], DateTimeOffset.UtcNow);
            try { await SaveCacheAsync(cachePath, snapshot, cancellation); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return snapshot with { Diagnostics = ["Ammo metadata downloaded; cache could not be saved: " + ex.Message] };
            }
            return snapshot;
        }
        catch (Exception ex) when (IsRefreshFailure(ex, cancellation))
        {
            string failure = "Ammo metadata refresh unavailable: " + ex.Message;
            return cached with { Diagnostics = cached.Diagnostics.Concat([failure]).ToArray() };
        }
    }

    /// <summary>Loads locally without network access. A stale cache remains clearly distinguishable from a current refresh.</summary>
    public static AmmoMetadataSnapshot LoadCache(string cachePath, TimeSpan? freshness = null)
    {
        TimeSpan ageLimit = ValidFreshness(freshness);
        try
        {
            if (!File.Exists(cachePath)) return Empty("No downloaded ammo metadata cache");
            if (new FileInfo(cachePath).Length > CacheByteLimit)
                throw new InvalidDataException("Ammo metadata cache exceeds its size limit");
            string json = File.ReadAllText(cachePath);
            using var document = JsonDocument.Parse(json);
            RejectDuplicateProperties(document.RootElement);
            var cache = JsonSerializer.Deserialize<MetadataCache>(json, CacheOptions)
                ?? throw new InvalidDataException("Ammo metadata cache is empty");
            if (cache.Schema != 1 || cache.ItemsEndpoint != ItemsEndpoint || cache.EnglishEndpoint != EnglishEndpoint
                || cache.RetrievedAt == default || cache.RetrievedAt > DateTimeOffset.UtcNow.AddMinutes(5)
                || cache.Items is null || cache.Items.Length == 0 || cache.Items.Length > 10000)
                throw new InvalidDataException("Ammo metadata cache provenance or timestamp is invalid");
            ValidateItems(cache.Items);
            AmmoPackRegistry.Validate(cache.Packs ?? [],cache.Items);
            bool stale = DateTimeOffset.UtcNow - cache.RetrievedAt > ageLimit;
            return new(Array.AsReadOnly(cache.Items), cache.RetrievedAt, Source, true, stale,
                stale ? ["Using previously downloaded ammo metadata; current refresh is needed"] : [],cache.Packs ?? []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or InvalidDataException
            or ArgumentException or OverflowException)
        {
            return Empty("Ammo metadata cache rejected: " + ex.Message);
        }
    }

    /// <summary>Validates the documented JSON producer contract. All loose-ammo identities participate in name uniqueness.</summary>
    public static AmmoMetadataSnapshot ParseResponses(string itemsJson, string englishJson, DateTimeOffset retrievedAt)
    {
        if (retrievedAt == default || retrievedAt > DateTimeOffset.UtcNow.AddMinutes(5))
            throw new InvalidDataException("Ammo metadata retrieval timestamp is invalid");
        if (Encoding.UTF8.GetByteCount(itemsJson) > ItemsByteLimit || Encoding.UTF8.GetByteCount(englishJson) > EnglishByteLimit)
            throw new InvalidDataException("Ammo metadata response exceeds its size limit");
        using var itemDocument = JsonDocument.Parse(itemsJson);
        using var englishDocument = JsonDocument.Parse(englishJson);
        ValidateEnvelope(itemDocument.RootElement);
        ValidateEnvelope(englishDocument.RootElement);
        if (!itemDocument.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Object
            || !data.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object
            || !englishDocument.RootElement.TryGetProperty("data", out var english) || english.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException("Ammo metadata requires item and English translation dictionaries");

        var result = new List<VerifiedAmmoItem>();
        foreach (var entry in items.EnumerateObject())
        {
            var item = entry.Value;
            if (item.ValueKind != JsonValueKind.Object) continue;
            bool ammoProperties = item.TryGetProperty("properties", out var declaredProperties)
                && declaredProperties.ValueKind == JsonValueKind.Object
                && StringProperty(declaredProperties, "propertiesType", out var declaredKind) && declaredKind == "ItemPropertiesAmmo";
            if (!item.TryGetProperty("types", out var types) || types.ValueKind != JsonValueKind.Array)
            {
                if (ammoProperties) throw new InvalidDataException("Loose-ammo type list is invalid for " + entry.Name);
                continue;
            }
            bool ammo = types.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "ammo");
            bool pack = types.EnumerateArray().Any(t => t.ValueKind == JsonValueKind.String && t.GetString() == "ammoBox");
            if (pack) continue;
            // The public feed tags hand grenades as "ammo" too. They are not
            // malformed loose bullets and must not abort the entire registry.
            bool handGrenade=types.EnumerateArray().Any(t=>t.ValueKind==JsonValueKind.String && t.GetString()=="grenade")
                && declaredProperties.ValueKind==JsonValueKind.Object
                && StringProperty(declaredProperties,"propertiesType",out var grenadeKind) && grenadeKind=="ItemPropertiesGrenade";
            // ShG-2 is an explicitly typed two-cell rocket, with no bullet
            // properties. Do not generalize this to missing/malformed rounds.
            bool rocket=!ammoProperties && declaredProperties.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                && StringProperty(item,"ammoType",out var rootAmmoType) && rootAmmoType=="grenade"
                && PositiveInteger(item,"width",out int rocketWidth) && rocketWidth==2
                && PositiveInteger(item,"height",out int rocketHeight) && rocketHeight==1;
            if(ammo && (handGrenade || rocket)) continue;
            if (!ammo)
            {
                if (ammoProperties) throw new InvalidDataException("Loose-ammo properties disagree with the item type for " + entry.Name);
                continue;
            }

            // Do not omit malformed loose ammo: omission could make a shared
            // abbreviation falsely unique in an otherwise credible registry.
            if (!IsItemId(entry.Name) || !StringProperty(item, "id", out var id) || id != entry.Name
                || !StringProperty(item, "name", out var nameKey) || nameKey != id + " Name"
                || !StringProperty(item, "shortName", out var codeKey) || codeKey != id + " ShortName"
                || !StringProperty(english, nameKey, out var fullName) || !ValidText(fullName, 512)
                || !StringProperty(english, codeKey, out var code) || !ValidText(code, 128)
                || fullName == nameKey || code == codeKey || AmmoCatalog.Normalize(code).Length == 0
                || !item.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Object
                || !StringProperty(properties, "propertiesType", out var kind) || kind != "ItemPropertiesAmmo"
                || !StringProperty(properties, "caliber", out var rawCalibre)
                || !properties.TryGetProperty("penetrationPower", out var penetration) || penetration.ValueKind != JsonValueKind.Number
                || !penetration.TryGetInt32(out int pen)
                || pen is < 0 or > 1000 || !PositiveInteger(item, "width", out int width)
                || !PositiveInteger(item, "height", out int height))
                throw new InvalidDataException("Loose-ammo identity, English label or penetration is invalid for " + entry.Name);

            string? calibre = CanonicalCalibre(rawCalibre);
            if (calibre is null)
                throw new InvalidDataException("Unsupported ammo calibre " + rawCalibre + " for " + id);
            string gridImage = "";
            if (item.TryGetProperty("gridImageLink", out var link) && link.ValueKind != JsonValueKind.Null)
            {
                if (link.ValueKind != JsonValueKind.String)
                    throw new InvalidDataException("Ammo grid image link is invalid for " + id);
                gridImage = link.GetString() ?? "";
                if(KnownPlaceholderImage(gridImage,"grid-image")) gridImage="";
                else if (gridImage.Length > 0 && !ValidGridImageUrl(id, gridImage))
                    throw new InvalidDataException("Ammo grid image link does not match its approved item ID for " + id);
            }
            string iconImage = ReadOptionalImageUrl(item, "iconLink", id, "icon");
            string baseImage = ReadOptionalImageUrl(item, "baseImageLink", id, "base-image");
            string ammoType=StringProperty(properties,"ammoType",out var declaredAmmoType)?declaredAmmoType:"bullet";
            bool applicable=ammoType is not ("grenade" or "flashbang") && rawCalibre is not ("Caliber26x75" or "Caliber20x1mm");
            result.Add(new(id, code.Trim(), calibre, pen, fullName.Trim(), gridImage, width, height, iconImage, baseImage,
                PenetrationApplicable:applicable));
        }
        if (result.Count == 0 || result.Count > 10000)
            throw new InvalidDataException("Ammo metadata contained no usable loose ammunition registry");
        ValidateItems(result);
        var ordered = result.OrderBy(i => i.ItemId, StringComparer.Ordinal).ToArray();
        var packs = AmmoPackRegistry.ParseItems(items,english,ordered);
        return new(Array.AsReadOnly(ordered), retrievedAt, Source, false, false, [],packs);
    }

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
        "Caliber57x28" => "5.7x28", "Caliber127x99" => ".50 BMG",
        "Caliber23x75" => "23x75", "Caliber20g" => "20 Gauge",
        "Caliber9x33R" => ".357 Magnum", "Caliber20x1mm" => "20x1",
        "Caliber127x33" => ".50 AE", "Caliber93x64" => "9.3x64",
        "Caliber784x49" => "7.84x49", "Caliber40x46" => "40x46",
        "Caliber40mmRU" => "40mm VOG", "Caliber30x29" => "30x29",
        "Caliber26x75" => "26x75",
        "Caliber58x42" => "5.8x42",
        _ => null
    };

    private async Task<string> GetJsonAsync(string endpoint, int limit, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Accept.ParseAdd("application/json");
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is { } finalUri && finalUri.AbsoluteUri != endpoint)
            throw new InvalidDataException("Ammo metadata redirected away from its approved endpoint");
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("Ammo metadata response exceeds its size limit");
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        int read;
        while ((read = await stream.ReadAsync(buffer, timeout.Token)) > 0)
        {
            if (memory.Length + read > limit) throw new InvalidDataException("Ammo metadata response exceeds its size limit");
            await memory.WriteAsync(buffer.AsMemory(0, read), timeout.Token);
        }
        return new UTF8Encoding(false, true).GetString(memory.GetBuffer(), 0, checked((int)memory.Length));
    }

    private static async Task SaveCacheAsync(string cachePath, AmmoMetadataSnapshot snapshot, CancellationToken cancellation)
    {
        var record = new MetadataCache(1, ItemsEndpoint, EnglishEndpoint, snapshot.RetrievedAt, snapshot.Items.ToArray(),snapshot.Packs?.ToArray());
        string contents = JsonSerializer.Serialize(record, CacheOptions);
        if (Encoding.UTF8.GetByteCount(contents) > CacheByteLimit)
            throw new InvalidDataException("Validated ammo metadata cache exceeds its size limit");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(cachePath))!);
        string temp = cachePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temp, contents, Encoding.UTF8, cancellation);
            cancellation.ThrowIfCancellationRequested();
            File.Move(temp, cachePath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static void ValidateItems(IEnumerable<VerifiedAmmoItem> items)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var penetrations = new Dictionary<(string Code, string Calibre), int>();
        var canonicalCalibres = new HashSet<string>(new[] { "Caliber556x45NATO", "Caliber545x39", "Caliber762x39",
            "Caliber762x51", "Caliber762x54R", "Caliber762x35", "Caliber86x70", "Caliber1143x23ACP", "Caliber46x30",
            "Caliber9x39", "Caliber9x19PARA", "Caliber366TKM", "Caliber127x55", "Caliber12g", "Caliber9x21",
            "Caliber762x25TT", "Caliber68x51", "Caliber9x18PM", "Caliber57x28", "Caliber127x99", "Caliber23x75",
            "Caliber20g", "Caliber9x33R", "Caliber20x1mm", "Caliber127x33", "Caliber93x64", "Caliber784x49",
            "Caliber40x46", "Caliber40mmRU", "Caliber30x29", "Caliber26x75", "Caliber58x42" }
            .Select(c => CanonicalCalibre(c)!), StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (item is null || !IsItemId(item.ItemId) || !ids.Add(item.ItemId)
                || !ValidText(item.Code, 128) || AmmoCatalog.Normalize(item.Code).Length == 0
                || !ValidText(item.FullName, 512) || !canonicalCalibres.Contains(item.Calibre)
                || item.Code == item.ItemId + " ShortName" || item.FullName == item.ItemId + " Name"
                || item.Penetration is < 0 or > 1000 || item.Width is < 1 or > 10 || item.Height is < 1 or > 10
                || item.GridImageUrl is null || item.GridImageUrl.Length > 0 && !ValidGridImageUrl(item.ItemId, item.GridImageUrl)
                || item.IconImageUrl is null || item.IconImageUrl.Length > 0 && !ValidImageUrl(item.ItemId,item.IconImageUrl,"icon")
                || item.BaseImageUrl is null || item.BaseImageUrl.Length > 0 && !ValidImageUrl(item.ItemId,item.BaseImageUrl,"base-image"))
                throw new InvalidDataException("Ammo metadata contains an invalid or duplicate item identity");
            if(item.ContentsAmmoItemId is null || item.IsPack || item.PackCount!=0) throw new InvalidDataException("Packet supplied as loose ammunition");
            var key = (AmmoCatalog.Normalize(item.Code), item.Calibre);
            if (penetrations.TryGetValue(key, out int previous) && previous != item.Penetration)
                throw new InvalidDataException("Different ammo items share a label/calibre but disagree on penetration: " + item.Code);
            penetrations.TryAdd(key, item.Penetration);
        }
    }

    private static bool ValidGridImageUrl(string id, string value)
        => ValidImageUrl(id,value,"grid-image");

    private static string ReadOptionalImageUrl(JsonElement item,string field,string id,string presentation)
    {
        if (!item.TryGetProperty(field,out var value) || value.ValueKind == JsonValueKind.Null) return "";
        if(value.ValueKind != JsonValueKind.String) throw new InvalidDataException("Invalid ammunition image URL for " + id);
        string url=value.GetString() ?? "";
        if(KnownPlaceholderImage(url,presentation)) return "";
        if(url.Length>0 && !ValidImageUrl(id,url,presentation))
            throw new InvalidDataException("Ammunition image URL does not match its item ID for " + id);
        return url;
    }

    private static bool KnownPlaceholderImage(string value,string presentation)
        => Uri.TryCreate(value,UriKind.Absolute,out var uri) && uri.Scheme=="https"
            && uri.Host=="assets.tarkov.dev" && uri.IsDefaultPort && uri.UserInfo.Length==0
            && uri.Query.Length==0 && uri.Fragment.Length==0
            && new[]{".webp",".png",".jpg"}.Any(ext=>uri.AbsolutePath==$"/unknown-item-{presentation}{ext}");

    private static bool ValidImageUrl(string id, string value,string presentation)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.Host != "assets.tarkov.dev" || !uri.IsDefaultPort || uri.UserInfo.Length > 0
            || uri.Query.Length > 0 || uri.Fragment.Length > 0) return false;
        return new[]{"webp","png","jpg","jpeg"}.Any(extension=>uri.AbsolutePath == $"/{id}-{presentation}.{extension}");
    }

    private static void ValidateEnvelope(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("Ammo metadata response is not an object");
        RejectDuplicateProperties(root);
        if (root.TryGetProperty("errors", out var errors)
            && (errors.ValueKind != JsonValueKind.Array || errors.GetArrayLength() > 0))
            throw new InvalidDataException("Ammo metadata service returned errors");
    }

    private static void RejectDuplicateProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new InvalidDataException("Ammo metadata contains duplicate JSON fields");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicateProperties(item);
    }

    private static bool StringProperty(JsonElement parent, string name, out string value)
    {
        value = "";
        if (!parent.TryGetProperty(name, out var property) || property.ValueKind != JsonValueKind.String) return false;
        value = property.GetString() ?? "";
        return !string.IsNullOrWhiteSpace(value);
    }
    private static bool PositiveInteger(JsonElement item, string name, out int value)
    {
        value = 0;
        return item.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.Number
            && property.TryGetInt32(out value) && value is >= 1 and <= 10;
    }
    private static bool ValidText(string? value, int limit)
        => !string.IsNullOrWhiteSpace(value) && value.Length <= limit && !value.Any(char.IsControl);
    private static bool IsItemId(string? value)
        => value is { Length: 24 } && value.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private static bool IsRefreshFailure(Exception error, CancellationToken cancellation)
        => error is HttpRequestException or IOException or InvalidDataException or JsonException or DecoderFallbackException
            || error is OperationCanceledException && !cancellation.IsCancellationRequested;
    private static TimeSpan ValidFreshness(TimeSpan? value)
        => value is null ? DefaultFreshness : value.Value > TimeSpan.Zero ? value.Value
            : throw new ArgumentOutOfRangeException(nameof(value), "Metadata freshness must be positive");
    private static AmmoMetadataSnapshot Empty(string diagnostic)
        => new([], default, Source, true, true, [diagnostic]);
    private sealed record MetadataCache(int Schema, string ItemsEndpoint, string EnglishEndpoint,
        DateTimeOffset RetrievedAt, VerifiedAmmoItem[] Items, VerifiedAmmoItem[]? Packs = null);
}
