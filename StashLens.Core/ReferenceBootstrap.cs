using System.Collections.Concurrent;
using System.Drawing;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

/// <summary>An exact item identity obtained from the current trusted metadata source.</summary>
public sealed record VerifiedAmmoItem(string ItemId, string Code, string Calibre, int Penetration,
    string FullName, string GridImageUrl, int Width, int Height,
    string IconImageUrl = "", string BaseImageUrl = "", string ContentsAmmoItemId = "", int PackCount = 0,
    bool PenetrationApplicable = true)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsPack => !string.IsNullOrEmpty(ContentsAmmoItemId);
}

public sealed record ReferenceBootstrapResult(IReadOnlyList<IconReference> References,
    int Downloaded, int Reused, int Failed, IReadOnlyList<string> Diagnostics)
{
    public bool CacheSaved { get; init; } = true;
}

/// <summary>
/// Builds independent item-bound references from the public Tarkov grid images.
/// The caller supplies trusted metadata and an image decoder; provisional user
/// screenshot references are never promoted. Supply an HTTP client with automatic
/// redirects disabled, because asset retrieval is restricted to one public host.
/// </summary>
public sealed class ReferenceBootstrap
{
    public const int MaximumImageBytes = 2 * 1024 * 1024;
    private const long MaximumCacheBytes = 32 * 1024 * 1024;
    private const int MaximumItems = 1024;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);
    // The complete catalog exceeds 32 MiB when every descriptor element is
    // indented. Keep the existing size guard and schema, omit whitespace only.
    private static readonly JsonSerializerOptions CacheJsonOptions = new(HybridRecognizer.JsonOptions) { WriteIndented = false };
    private readonly HttpClient _client;
    private readonly Func<byte[], PixelImage> _decode;

    public ReferenceBootstrap(HttpClient client, Func<byte[], PixelImage> decode)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _decode = decode ?? throw new ArgumentNullException(nameof(decode));
    }

    /// <summary>Read-only startup loading. Identity and URL must match trusted metadata.</summary>
    public static IReadOnlyList<IconReference> LoadCache(string cachePath, IEnumerable<VerifiedAmmoItem> trustedItems)
    {
        var trusted = SelectTrusted(trustedItems, null);
        return ReadCache(cachePath).Where(record => trusted.TryGetValue(record.Item.ItemId, out var item)
            && SameIdentity(record.Item, item)).Select(record => record.Reference with {ItemId=record.Item.ItemId}).ToArray();
    }

    /// <summary>
    /// Download at most four assets at a time. Each failed item retains an earlier
    /// matching verified cache entry; cancellation does not replace the cache.
    /// Refresh can explicitly retry already cached assets after a game-data update.
    /// </summary>
    public async Task<ReferenceBootstrapResult> BuildAsync(IEnumerable<VerifiedAmmoItem> trustedItems,
        string cachePath, CancellationToken cancellation, bool refresh = false)
    {
        cancellation.ThrowIfCancellationRequested();
        var diagnostics = new ConcurrentQueue<string>();
        var trusted = SelectTrusted(trustedItems, diagnostics);
        var records = new ConcurrentDictionary<string, CacheEntry>(ReadCache(cachePath)
            .Select(record => new KeyValuePair<string, CacheEntry>(record.Item.ItemId, record)));
        int downloaded = 0, reused = 0, failed = diagnostics.Count;
        await Parallel.ForEachAsync(trusted.Values, new ParallelOptions {
            MaxDegreeOfParallelism = 4, CancellationToken = cancellation
        }, async (item, token) =>
        {
            records.TryGetValue(item.ItemId, out var previous);
            bool matchingPrevious = previous is not null && SameIdentity(previous.Item, item);
            if (!refresh && matchingPrevious && DateTimeOffset.UtcNow - previous!.RetrievedAt <= CacheLifetime)
            {
                // Numeric/name metadata may be refreshed independently. Preserve
                // the exact downloaded URL spelling recorded in its provenance.
                records[item.ItemId] = previous! with { Item = previous!.Item with {
                    Penetration = item.Penetration, FullName = item.FullName
                } };
                Interlocked.Increment(ref reused);
                return;
            }
            try
            {
                var record = await DownloadAsync(item, token);
                records[item.ItemId] = record;
                Interlocked.Increment(ref downloaded);
            }
            catch (Exception exception) when (!token.IsCancellationRequested
                && exception is HttpRequestException or IOException or InvalidDataException
                    or OperationCanceledException or ArgumentException or NotSupportedException
                    or FormatException or InvalidOperationException)
            {
                Interlocked.Increment(ref failed);
                diagnostics.Enqueue($"{item.ItemId}: grid reference unavailable ({exception.GetType().Name})");
                if (matchingPrevious) Interlocked.Increment(ref reused);
            }
        });
        cancellation.ThrowIfCancellationRequested();
        // Keep successful previous records even when a partial metadata response
        // omits them. Only records matching this trusted snapshot are returned.
        var saved = records.Values.OrderBy(record => record.Item.ItemId, StringComparer.Ordinal).ToArray();
        if (saved.Length > MaximumItems) throw new InvalidDataException("Verified reference cache exceeds the item limit");
        var cacheError = await ReferenceCacheFile.TrySaveAsync(cachePath, new CacheDocument(1, saved),
            MaximumCacheBytes, CacheJsonOptions, cancellation);
        if (cacheError is not null)
            diagnostics.Enqueue($"Grid image cache could not be saved ({cacheError.GetType().Name}, 0x{cacheError.HResult:X8}).");
        var references = saved.Where(record => trusted.TryGetValue(record.Item.ItemId, out var item)
            && SameIdentity(record.Item, item)).Select(record => record.Reference with {ItemId=record.Item.ItemId}).ToArray();
        return new(references, downloaded, reused, failed, diagnostics.Order(StringComparer.Ordinal).ToArray())
            { CacheSaved = cacheError is null };
    }

    private async Task<CacheEntry> DownloadAsync(VerifiedAmmoItem item, CancellationToken cancellation)
    {
        if (!ApprovedUrl(item, out var url)) throw new InvalidDataException("Invalid grid-image identity URL");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(DownloadTimeout);
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is Uri final && final != url)
            throw new InvalidDataException("Grid-image redirects are not accepted");
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && mediaType is not ("image/png" or "image/webp" or "image/jpeg" or "application/octet-stream"))
            throw new InvalidDataException("Grid-image response is not an image");
        if (response.Content.Headers.ContentLength > MaximumImageBytes)
            throw new InvalidDataException("Grid-image response exceeds the size limit");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, timeout.Token);
            if (read == 0) break;
            if (bytes.Length + read > MaximumImageBytes)
                throw new InvalidDataException("Grid-image response exceeds the size limit");
            bytes.Write(buffer, 0, read);
        }
        if (bytes.Length == 0) throw new InvalidDataException("Empty grid image");
        timeout.Token.ThrowIfCancellationRequested();
        byte[] encoded = bytes.ToArray();
        var image = _decode(encoded);
        if (image is null || image.Width != item.Width * 63 + 1 || image.Height != item.Height * 63 + 1)
            throw new InvalidDataException("Grid-image dimensions do not match the metadata item");
        var tile = image.Crop(new Rectangle(1, 1, item.Width * 63 - 1, 62));
        var features = HybridRecognizer.IconFeatures(tile);
        if (!ValidFeatures(features) || features.Select(Math.Abs).Average() < .02)
            throw new InvalidDataException("Empty or placeholder grid-image content");
        var glyph = HybridRecognizer.GlyphFeatures(tile);
        // Some legitimate grid sources omit the header. Keep their real icon,
        // rather than manufacturing a label template from metadata text.
        float[]? label = glyph.Any(value => value > 0) ? glyph : null;
        string hash = Convert.ToHexString(SHA256.HashData(encoded));
        var retrieved = DateTimeOffset.UtcNow;
        var reference = new IconReference(item.Code, item.Calibre, features,
            Source(item, hash, retrieved), true, label, item.IsPack ? "sealed-pack" : "loose-round", item.ItemId);
        return new(item, reference, hash, DescriptorHash(reference), retrieved);
    }

    private static Dictionary<string, VerifiedAmmoItem> SelectTrusted(IEnumerable<VerifiedAmmoItem> items,
        ConcurrentQueue<string>? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(items);
        var groups = items.Take(MaximumItems + 1).ToArray();
        if (groups.Length > MaximumItems) throw new InvalidDataException("Too many ammunition metadata items");
        var output = new Dictionary<string, VerifiedAmmoItem>(StringComparer.Ordinal);
        foreach (var group in groups.Where(item => item is not null).GroupBy(item => item.ItemId))
        {
            var entries = group.Distinct().ToArray();
            if (entries.Length != 1 || !ValidItem(entries[0]))
            {
                // Item IDs alone are safe diagnostics; never echo arbitrary URLs
                // or caller-provided metadata strings into logs.
                string id = Regex.IsMatch(group.Key ?? "", "^[a-f0-9]{24}$") ? group.Key! : "invalid item";
                diagnostics?.Enqueue($"{id}: unsupported or conflicting grid-image metadata");
                continue;
            }
            output.Add(entries[0].ItemId, entries[0]);
        }
        return output;
    }

    private static bool ValidItem(VerifiedAmmoItem item)
        => item is not null && Regex.IsMatch(item.ItemId ?? "", "^[a-f0-9]{24}$")
           && item.ContentsAmmoItemId is not null && !string.IsNullOrWhiteSpace(item.Code) && item.Code.Length <= 64
           && !string.IsNullOrWhiteSpace(item.Calibre) && item.Calibre.Length <= 64
           && !string.IsNullOrWhiteSpace(item.FullName) && item.FullName.Length <= 256
           && item.Penetration is >= 0 and <= 1000 && item.Height == 1
           && (item.IsPack ? item.Width is 1 or 2 && Regex.IsMatch(item.ContentsAmmoItemId,"^[a-f0-9]{24}$")
               && item.PackCount is >= 1 and <= 1000 : item.Width == 1 && item.PackCount == 0)
           && ApprovedUrl(item, out _);

    private static bool ApprovedUrl(VerifiedAmmoItem item, out Uri url)
    {
        url = null!;
        if (!Uri.TryCreate(item.GridImageUrl, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps || parsed.Port != 443
            || !parsed.Host.Equals("assets.tarkov.dev", StringComparison.OrdinalIgnoreCase)
            || parsed.UserInfo.Length != 0 || parsed.Query.Length != 0 || parsed.Fragment.Length != 0) return false;
        if (!new[] { ".png", ".webp", ".jpg" }.Any(extension => parsed.AbsolutePath
            .Equals($"/{item.ItemId}-grid-image{extension}", StringComparison.Ordinal))) return false;
        url = parsed;
        return true;
    }

    private static bool SameIdentity(VerifiedAmmoItem cached, VerifiedAmmoItem current)
        => cached.ItemId == current.ItemId && cached.Code == current.Code && cached.Calibre == current.Calibre
           && cached.Width == current.Width && cached.Height == current.Height
           && cached.ContentsAmmoItemId == current.ContentsAmmoItemId && cached.PackCount == current.PackCount
           && ApprovedUrl(cached, out var first) && ApprovedUrl(current, out var second) && first == second;

    private static string Source(VerifiedAmmoItem item, string hash, DateTimeOffset retrieved)
        => $"tarkov.dev grid image; item_id={item.ItemId}; url={item.GridImageUrl}; encoded_sha256={hash}; retrieved_utc={retrieved:O}";

    private static string DescriptorHash(IconReference reference,bool windowsNewlines=false)
        => DescriptorChecksums.Compute(new {
            reference.Code, reference.Calibre, reference.Features, reference.LabelFeatures, reference.Presentation
        },windowsNewlines);

    private static bool ValidFeatures(float[]? features)
        => features is not null && features.Length == HybridRecognizer.FeatureLength && features.All(float.IsFinite);

    private static IReadOnlyList<CacheEntry> ReadCache(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length > MaximumCacheBytes) return [];
            var document = JsonSerializer.Deserialize<CacheDocument>(stream, HybridRecognizer.JsonOptions);
            if (document is null || document.Version != 1 || document.Items is null || document.Items.Length > MaximumItems) return [];
            return document.Items.Where(ValidCached).GroupBy(record => record.Item.ItemId)
                .Where(group => group.Count() == 1).Select(group => group.Single()).ToArray();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException) { return []; }
    }

    private static bool ValidCached(CacheEntry record)
    {
        if (record is null || record.Item is null || record.Reference is null || !ValidItem(record.Item)
            || !Regex.IsMatch(record.EncodedSha256 ?? "", "^[A-F0-9]{64}$")
            || !record.Reference.CalibreVerified || record.Reference.Presentation != (record.Item.IsPack ? "sealed-pack" : "loose-round")
            || record.Reference.Code != record.Item.Code || record.Reference.Calibre != record.Item.Calibre
            || record.Reference.ItemId is not null && record.Reference.ItemId!=record.Item.ItemId
            || record.Reference.CalibreAlternativeIds is not null
            || !ValidFeatures(record.Reference.Features) || record.Reference.Features.Select(Math.Abs).Average() < .02
            || record.Reference.LabelFeatures is not null && (record.Reference.LabelFeatures.Length != 96 * 24
                || record.Reference.LabelFeatures.Any(value => !float.IsFinite(value)))
            || record.RetrievedAt > DateTimeOffset.UtcNow.AddMinutes(5)
            || record.Reference.Source != Source(record.Item, record.EncodedSha256!, record.RetrievedAt)) return false;
        return record.DescriptorSha256 == DescriptorHash(record.Reference)
            || record.DescriptorSha256 == DescriptorHash(record.Reference,windowsNewlines:true);
    }

    private sealed record CacheDocument(int Version, CacheEntry[] Items);
    private sealed record CacheEntry(VerifiedAmmoItem Item, IconReference Reference, string EncodedSha256,
        string DescriptorSha256, DateTimeOffset RetrievedAt);
}
