using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StashLens.Recognition;

namespace StashLens.Services;

internal sealed record ItemImageReference(string Path, int Width, int Height);

internal sealed record ItemImageIndex(
    IReadOnlyDictionary<string, ItemImageReference> Files,
    IReadOnlySet<string> Duplicates,
    int ReferenceFiles)
{
    private sealed record Entry(long Bytes, long UpdatedUtc, string Digest);

    internal static ItemImageIndex Load(string directory, IReadOnlyList<ItemQuote> items, bool persist,
        CancellationToken token)
    {
        string location = Path.GetFullPath(directory);
        string key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(location)));
        string path = Path.Combine(App.DataFolder, "item-template-cache", "index-v1-" + key + ".json");
        var previous = persist ? ReadCache(path) : new();
        var known = items.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
        var entries = new Dictionary<string, Entry>(StringComparer.Ordinal);
        var files = new Dictionary<string, ItemImageReference>(StringComparer.Ordinal);
        Span<byte> header = stackalloc byte[29];
        int referenceFiles = 0;

        foreach (string source in Directory.EnumerateFiles(location, "*.png"))
        {
            token.ThrowIfCancellationRequested();
            string id = Path.GetFileNameWithoutExtension(source);
            if (!known.Contains(id)) continue;
            referenceFiles++;
            using var stream = File.OpenRead(source);
            if (!ReadHeader(stream, header)) continue;
            int width = Slots(BinaryPrimitives.ReadInt32BigEndian(header[16..20]));
            int height = Slots(BinaryPrimitives.ReadInt32BigEndian(header[20..24]));
            if (width == 0 || height == 0) continue;
            long bytes = stream.Length, updated = File.GetLastWriteTimeUtc(source).Ticks;
            Entry entry;
            if (previous.TryGetValue(id, out var saved) && saved.Bytes == bytes && saved.UpdatedUtc == updated
                && saved.Digest is { Length: 64 })
            {
                entry = saved;
            }
            else
            {
                stream.Position = 0;
                entry = new(bytes, updated, Convert.ToHexString(SHA256.HashData(stream)));
            }
            entries.Add(id, entry);
            files.Add(id, new(source, width, height));
        }

        if (entries.Count == 0) throw new InvalidDataException("No usable canonical item images were found.");
        token.ThrowIfCancellationRequested();
        if (persist && (previous.Count != entries.Count
                || entries.Any(pair => !previous.TryGetValue(pair.Key, out var entry) || entry != pair.Value)))
            WriteCache(path, entries);

        var duplicates = entries.GroupBy(pair => pair.Value.Digest, StringComparer.Ordinal)
            .Where(group => group.Count() > 1).SelectMany(group => group.Select(pair => pair.Key))
            .ToHashSet(StringComparer.Ordinal);
        return new(files, duplicates, referenceFiles);
    }

    private static bool ReadHeader(Stream stream, Span<byte> header)
        => stream.ReadAtLeast(header, header.Length, false) == header.Length
            && header[0] == 137 && header[1..8].SequenceEqual("PNG\r\n\u001A\n"u8)
            && header[12..16].SequenceEqual("IHDR"u8) && header[25] == 6;

    private static int Slots(int pixels)
    {
        int pitch = ItemGridGeometry.SlotPixels;
        return pixels > 1 && (pixels - 1) % pitch == 0 && (pixels - 1) / pitch <= 16
            ? (pixels - 1) / pitch : 0;
    }

    private static Dictionary<string, Entry> ReadCache(string path)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, Entry>>(File.ReadAllText(path)) ?? new(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return new();
        }
    }

    private static void WriteCache(string path, Dictionary<string, Entry> entries)
    {
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(temporary, JsonSerializer.Serialize(entries));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The index is optional. Item matching can use the images immediately.
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
