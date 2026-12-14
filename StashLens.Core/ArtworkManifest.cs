using System.Security.Cryptography;
using System.Text.Json;

namespace StashLens.Recognition;

public sealed record ArtworkItem(string ItemId,string Code,string Calibre,string Url,string Status,
    string? Path=null,int Width=0,int Height=0,long Bytes=0,string? Sha256=null,string? Reason=null);
public sealed record ArtworkDocument(int Schema,DateTimeOffset CapturedAt,string Source,string MetadataSha256,
    string Purpose,ArtworkItem[] Items);

/// <summary>Genuine high-resolution display art is isolated from recognition templates.</summary>
public static class ArtworkManifest
{
    public static ArtworkDocument Validate(string directory)
    {
        string manifest=System.IO.Path.Combine(directory,"manifest.json");
        if(new FileInfo(manifest).Length>1024*1024) throw new InvalidDataException("Artwork manifest too large");
        var document=JsonSerializer.Deserialize<ArtworkDocument>(File.ReadAllBytes(manifest),HybridRecognizer.JsonOptions)
            ?? throw new InvalidDataException("Invalid artwork manifest");
        if(document.Schema!=1 || document.Source!=AmmoMetadataService.ItemsEndpoint || document.MetadataSha256?.Length!=64 || document.Items is null
            || document.Items.Length is <1 or >1000 || document.Items.Select(i=>i.ItemId).Distinct().Count()!=document.Items.Length)
            throw new InvalidDataException("Unsupported artwork scope");
        foreach(var item in document.Items)
        {
            if(item is null || item.ItemId?.Length!=24 || !item.ItemId.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f'))
                throw new InvalidDataException("Invalid artwork item ID");
            if(item.Status=="unavailable") continue;
            if(item.Status!="downloaded" || item.Path!=item.ItemId+".webp"
                || item.Url!="https://assets.tarkov.dev/"+item.ItemId+"-512.webp" || item.Width!=512 || item.Height!=512
                || item.Bytes is <1 or >2*1024*1024 || item.Sha256?.Length!=64) throw new InvalidDataException("Unbound artwork source");
            string path=System.IO.Path.Combine(directory,item.Path);
            if(new FileInfo(path).Length!=item.Bytes) throw new InvalidDataException("Artwork length mismatch");
            using var stream=File.OpenRead(path);
            if(Convert.ToHexStringLower(SHA256.HashData(stream))!=item.Sha256) throw new InvalidDataException("Artwork checksum mismatch");
        }
        return document;
    }
}
