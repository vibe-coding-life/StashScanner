using System.Collections.Concurrent;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public sealed record MaskedReferenceBootstrapResult(IReadOnlyList<MaskedIconReference> References,
    int Downloaded, int Reused, int Failed, IReadOnlyList<string> Diagnostics)
{
    public bool CacheSaved { get; init; } = true;
}

/// <summary>
/// Downloads real item-ID-bound alpha images. An opaque grid/icon image cannot
/// become a transparent template by guessing its background. The caller supplies
/// trusted loose-ammo metadata and an HTTP client with redirects disabled.
/// </summary>
public sealed class MaskedReferenceBootstrap
{
    public const int MaximumImageBytes = ReferenceImageDecoder.MaximumEncodedBytes;
    private const long MaximumCacheBytes = 32 * 1024 * 1024;
    private const int MaximumItems = 1024;
    private static readonly TimeSpan DownloadTimeout = TimeSpan.FromSeconds(20);
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromDays(7);
    private static readonly JsonSerializerOptions CacheJsonOptions = new(HybridRecognizer.JsonOptions) { WriteIndented = false };
    private static readonly DateTimeOffset EarliestRetrieval = new(2020, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private readonly HttpClient _client;
    private readonly Func<byte[], AlphaImage> _decode;

    public MaskedReferenceBootstrap(HttpClient client, Func<byte[], AlphaImage> decode)
    {
        _client = client ?? throw new ArgumentNullException(nameof(client));
        _decode = decode ?? throw new ArgumentNullException(nameof(decode));
    }

    public static IReadOnlyList<MaskedIconReference> LoadCache(string cachePath,
        IEnumerable<VerifiedAmmoItem> trustedItems)
    {
        var trusted = SelectTrusted(trustedItems, null);
        return ReadCache(cachePath).Where(record => trusted.TryGetValue(record.Item.ItemId, out var item)
            && SameIdentity(record, item)).Select(record => record.Reference).ToArray();
    }

    /// <summary>Read existing checksum-bound base images; never modify the source library.</summary>
    public async Task<MaskedReferenceBootstrapResult> ImportLocalAsync(string directory,
        IEnumerable<VerifiedAmmoItem> trustedItems,string cachePath,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string manifestPath=Path.Combine(directory,"manifest.json");
        if(!File.Exists(manifestPath) || new FileInfo(manifestPath).Length>8*1024*1024)
            throw new InvalidDataException("Choose the extracted image library folder containing manifest.json and icons.");
        byte[] manifestBytes=await File.ReadAllBytesAsync(manifestPath,cancellation);
        string manifestHash=Convert.ToHexString(SHA256.HashData(manifestBytes));
        using var document=JsonDocument.Parse(manifestBytes);
        var root=document.RootElement;
        if(!root.TryGetProperty("schemaVersion",out var schema) || !schema.TryGetInt32(out int version) || version!=1
            || !root.TryGetProperty("sources",out var sources) || sources.ValueKind!=JsonValueKind.Object
            || !sources.TryGetProperty("catalog",out var catalog) || catalog.GetString()!=AmmoMetadataService.ItemsEndpoint
            || !root.TryGetProperty("files",out var files) || files.ValueKind!=JsonValueKind.Array || files.GetArrayLength()>20000)
            throw new InvalidDataException("Unsupported image library identity/provenance format.");
        var diagnostics=new ConcurrentQueue<string>();
        var trusted=SelectTrusted(trustedItems.Where(i=>!i.IsPack),diagnostics);
        var records=ReadCache(cachePath).ToDictionary(r=>r.Item.ItemId,StringComparer.Ordinal);
        var entries=files.EnumerateArray().Where(e=>e.ValueKind==JsonValueKind.Object
            && e.TryGetProperty("path",out var p) && p.ValueKind==JsonValueKind.String)
            .GroupBy(e=>e.GetProperty("path").GetString()!,StringComparer.Ordinal)
            .ToDictionary(g=>g.Key,g=>g.ToArray(),StringComparer.Ordinal);
        int imported=0,failed=0;
        foreach(var item in trusted.Values)
        {
            cancellation.ThrowIfCancellationRequested();
            string name=$"icons/{item.ItemId}.png";
            if(!entries.TryGetValue(name,out var candidates)) continue;
            try
            {
                if(candidates.Length!=1) throw new InvalidDataException("Duplicate image identity");
                var entry=candidates[0];
                if(!entry.TryGetProperty("source",out var origin) || origin.ValueKind!=JsonValueKind.String
                    || !ApprovedUrl(item.ItemId,origin.GetString()??"","base-image",out var url)
                    || !ApprovedImages(item).Any(approved=>approved==url)
                    || !entry.TryGetProperty("sha256",out var digest) || digest.ValueKind!=JsonValueKind.String
                    || !Regex.IsMatch(digest.GetString()??"","^[a-fA-F0-9]{64}$"))
                    throw new InvalidDataException("Image identity does not match trusted metadata");
                // Construct the filename from a validated ID, never a manifest path.
                string path=Path.Combine(directory,"icons",item.ItemId+".png");
                if(!File.Exists(path) || new FileInfo(path).Length>MaximumImageBytes)
                    throw new InvalidDataException("Image file missing or oversized");
                byte[] encoded=await File.ReadAllBytesAsync(path,cancellation);
                string hash=Convert.ToHexString(SHA256.HashData(encoded));
                if(!hash.Equals(digest.GetString(),StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Image checksum mismatch");
                var retrieved=DateTimeOffset.UtcNow;
                var reference=MaskedIconMatcher.Create(item,_decode(encoded),
                    Source(item.ItemId,url.AbsoluteUri,hash,retrieved,manifestHash));
                records[item.ItemId]=new(item,url.AbsoluteUri,reference,hash,DescriptorHash(reference),retrieved,manifestHash);
                imported++;
            }
            catch(Exception error) when(!cancellation.IsCancellationRequested && ExpectedFailure(error))
            {failed++;diagnostics.Enqueue($"{item.ItemId}: local image rejected ({error.GetType().Name})");}
        }
        if(imported==0) throw new InvalidDataException("No valid exact-ID bullet images were imported; existing references were preserved.");
        if(records.Count>MaximumItems) throw new InvalidDataException("Masked reference cache exceeds the item limit.");
        cancellation.ThrowIfCancellationRequested();
        var saved = records.Values.OrderBy(r => r.Item.ItemId, StringComparer.Ordinal).ToArray();
        await ReferenceCacheFile.SaveAsync(cachePath, new CacheDocument(1, saved), MaximumCacheBytes, CacheJsonOptions, cancellation);
        var references=records.Values.Where(r=>trusted.TryGetValue(r.Item.ItemId,out var item) && SameIdentity(r,item))
            .Select(r=>r.Reference).ToArray();
        return new(references,imported,references.Length-imported,failed,diagnostics.ToArray());
    }

    public async Task<MaskedReferenceBootstrapResult> BuildAsync(IEnumerable<VerifiedAmmoItem> trustedItems,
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
            bool matchingPrevious = previous is not null && SameIdentity(previous, item);
            if (!refresh && matchingPrevious && DateTimeOffset.UtcNow - previous!.RetrievedAt <= CacheLifetime)
            {
                records[item.ItemId] = previous! with { Item = item };
                Interlocked.Increment(ref reused);
                return;
            }
            try
            {
                records[item.ItemId] = await DownloadAsync(item, token);
                Interlocked.Increment(ref downloaded);
            }
            catch (Exception exception) when (!token.IsCancellationRequested && ExpectedFailure(exception))
            {
                Interlocked.Increment(ref failed);
                diagnostics.Enqueue($"{item.ItemId}: alpha reference unavailable ({exception.GetType().Name})");
                if (matchingPrevious) Interlocked.Increment(ref reused);
            }
        });
        cancellation.ThrowIfCancellationRequested();
        var saved = records.Values.OrderBy(record => record.Item.ItemId, StringComparer.Ordinal).ToArray();
        if (saved.Length > MaximumItems) throw new InvalidDataException("Masked reference cache exceeds the item limit");
        var cacheError = await ReferenceCacheFile.TrySaveAsync(cachePath, new CacheDocument(1, saved),
            MaximumCacheBytes, CacheJsonOptions, cancellation);
        if (cacheError is not null)
            diagnostics.Enqueue($"Bullet image cache could not be saved ({cacheError.GetType().Name}, 0x{cacheError.HResult:X8}).");
        var references = saved.Where(record => trusted.TryGetValue(record.Item.ItemId, out var item)
            && SameIdentity(record, item)).Select(record => record.Reference).ToArray();
        return new(references, downloaded, reused, failed, diagnostics.Order(StringComparer.Ordinal).ToArray())
            { CacheSaved = cacheError is null };
    }

    private async Task<CacheEntry> DownloadAsync(VerifiedAmmoItem item, CancellationToken cancellation)
    {
        Exception? lastFailure = null;
        // The producer's base image preserves source transparency on the exact
        // 64px item canvas; its ordinary icon is usually already opaque.
        foreach (var url in ApprovedImages(item))
        {
            cancellation.ThrowIfCancellationRequested();
            try { return await DownloadImageAsync(item, url, cancellation); }
            catch (Exception exception) when (!cancellation.IsCancellationRequested && ExpectedFailure(exception))
            { lastFailure = exception; }
        }
        throw new InvalidDataException("No valid transparent image is available for this item", lastFailure);
    }

    private async Task<CacheEntry> DownloadImageAsync(VerifiedAmmoItem item, Uri url, CancellationToken cancellation)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(DownloadTimeout);
        using var response = await _client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
        response.EnsureSuccessStatusCode();
        if (response.RequestMessage?.RequestUri is Uri final && final != url)
            throw new InvalidDataException("Alpha-image redirects are not accepted");
        string? mediaType = response.Content.Headers.ContentType?.MediaType;
        if (mediaType is not null && mediaType is not ("image/png" or "image/webp" or "image/jpeg" or "application/octet-stream"))
            throw new InvalidDataException("Alpha-image response is not an image");
        if (response.Content.Headers.ContentLength > MaximumImageBytes)
            throw new InvalidDataException("Alpha-image response exceeds the size limit");
        await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var bytes = new MemoryStream();
        var buffer = new byte[81920];
        while (true)
        {
            int read = await stream.ReadAsync(buffer, timeout.Token);
            if (read == 0) break;
            if (bytes.Length + read > MaximumImageBytes)
                throw new InvalidDataException("Alpha-image response exceeds the size limit");
            bytes.Write(buffer, 0, read);
        }
        if (bytes.Length == 0) throw new InvalidDataException("Empty alpha image");
        timeout.Token.ThrowIfCancellationRequested();
        byte[] encoded = bytes.ToArray();
        var image = _decode(encoded);
        if (image is null || image.Width != 64 || image.Height != 64)
            throw new InvalidDataException("Alpha-image dimensions do not match the one-slot item canvas");
        string hash = Convert.ToHexString(SHA256.HashData(encoded));
        var retrieved = DateTimeOffset.UtcNow;
        string source = Source(item.ItemId, url.AbsoluteUri, hash, retrieved);
        var reference = MaskedIconMatcher.Create(item, image, source);
        if (!MaskedIconMatcher.IsValid(reference)) throw new InvalidDataException("Invalid alpha descriptor");
        return new(item, url.AbsoluteUri, reference, hash, DescriptorHash(reference), retrieved);
    }

    private static Dictionary<string, VerifiedAmmoItem> SelectTrusted(IEnumerable<VerifiedAmmoItem> items,
        ConcurrentQueue<string>? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(items);
        var input = items.Take(MaximumItems + 1).ToArray();
        if (input.Length > MaximumItems) throw new InvalidDataException("Too many ammunition metadata items");
        var output = new Dictionary<string, VerifiedAmmoItem>(StringComparer.Ordinal);
        foreach (var group in input.Where(item => item is not null).GroupBy(item => item.ItemId))
        {
            var entries = group.Distinct().ToArray();
            if (entries.Length != 1 || !ValidItem(entries[0]))
            {
                string id = Regex.IsMatch(group.Key ?? "", "^[a-f0-9]{24}$") ? group.Key! : "invalid item";
                diagnostics?.Enqueue($"{id}: unsupported or conflicting alpha-image metadata");
                continue;
            }
            output.Add(entries[0].ItemId, entries[0]);
        }
        return output;
    }

    private static bool ValidItem(VerifiedAmmoItem item)
        => item is not null && !string.IsNullOrEmpty(item.ItemId) && Regex.IsMatch(item.ItemId, "^[a-f0-9]{24}$")
           && !string.IsNullOrWhiteSpace(item.Code) && item.Code.Length <= 64
           && !string.IsNullOrWhiteSpace(item.Calibre) && item.Calibre.Length <= 64
           && !string.IsNullOrWhiteSpace(item.FullName) && item.FullName.Length <= 256
           && item.Penetration is >= 0 and <= 300 && item.Width == 1 && item.Height == 1
           && item.BaseImageUrl is not null && item.IconImageUrl is not null
           && (item.BaseImageUrl.Length == 0 || ApprovedUrl(item.ItemId, item.BaseImageUrl, "base-image", out _))
           && (item.IconImageUrl.Length == 0 || ApprovedUrl(item.ItemId, item.IconImageUrl, "icon", out _))
           && ApprovedImages(item).Any();

    private static IEnumerable<Uri> ApprovedImages(VerifiedAmmoItem item)
    {
        if (ApprovedUrl(item.ItemId, item.BaseImageUrl, "base-image", out var baseUrl)) yield return baseUrl;
        if (ApprovedUrl(item.ItemId, item.IconImageUrl, "icon", out var iconUrl)) yield return iconUrl;
    }

    private static bool ApprovedUrl(string id, string value, string kind, out Uri url)
    {
        url = null!;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var parsed)
            || parsed.Scheme != Uri.UriSchemeHttps || parsed.Port != 443
            || !parsed.Host.Equals("assets.tarkov.dev", StringComparison.OrdinalIgnoreCase)
            || parsed.UserInfo.Length != 0 || parsed.Query.Length != 0 || parsed.Fragment.Length != 0) return false;
        if (!new[] { ".png", ".webp", ".jpg" }.Any(extension => parsed.AbsolutePath
            .Equals($"/{id}-{kind}{extension}", StringComparison.Ordinal))) return false;
        url = parsed;
        return true;
    }

    private static bool SameIdentity(CacheEntry cached, VerifiedAmmoItem current)
        => cached.Item.ItemId == current.ItemId && cached.Item.Code == current.Code
           && cached.Item.Calibre == current.Calibre && cached.Item.Width == current.Width
           && cached.Item.Height == current.Height && Uri.TryCreate(cached.AssetUrl, UriKind.Absolute, out var asset)
           && ApprovedImages(current).Any(url => url == asset);

    private static string Source(string itemId, string url, string hash, DateTimeOffset retrieved,string? localManifestSha256=null)
        => $"tarkov.dev alpha image; item_id={itemId}; url={url}; encoded_sha256={hash}; retrieved_utc={retrieved:O}"
            +(localManifestSha256 is null?"":$"; local_manifest_sha256={localManifestSha256}; input=checksum-verified-normalized-PNG");

    private static string DescriptorHash(MaskedIconReference reference,bool windowsNewlines=false)
        => DescriptorChecksums.Compute(new {
            reference.ItemId, reference.Code, reference.Calibre, reference.BodyRgb, reference.OpaqueMask, reference.Version
        },windowsNewlines);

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
            || !SameIdentity(record, record.Item)
            || !Regex.IsMatch(record.EncodedSha256 ?? "", "^[A-F0-9]{64}$")
            || record.Reference.ItemId != record.Item.ItemId || record.Reference.Code != record.Item.Code
            || record.Reference.Calibre != record.Item.Calibre || !MaskedIconMatcher.IsValid(record.Reference)
            || record.RetrievedAt < EarliestRetrieval
            || record.RetrievedAt > DateTimeOffset.UtcNow.AddMinutes(5)
            || record.LocalManifestSha256 is not null && !Regex.IsMatch(record.LocalManifestSha256,"^[A-F0-9]{64}$")
            || record.Reference.Source != Source(record.Item.ItemId, record.AssetUrl, record.EncodedSha256!, record.RetrievedAt,record.LocalManifestSha256)) return false;
        return record.DescriptorSha256 == DescriptorHash(record.Reference)
            || record.DescriptorSha256 == DescriptorHash(record.Reference,windowsNewlines:true);
    }

    private static bool ExpectedFailure(Exception exception)
        => exception is HttpRequestException or IOException or InvalidDataException or OperationCanceledException
            or ArgumentException or NotSupportedException or FormatException or InvalidOperationException;

    private sealed record CacheDocument(int Version, CacheEntry[] Items);
    private sealed record CacheEntry(VerifiedAmmoItem Item, string AssetUrl, MaskedIconReference Reference,
        string EncodedSha256, string DescriptorSha256, DateTimeOffset RetrievedAt,string? LocalManifestSha256=null);
}
