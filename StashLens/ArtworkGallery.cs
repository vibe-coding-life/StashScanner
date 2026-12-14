using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StashLens.Recognition;

namespace StashLens;

internal sealed class ArtworkGallery
{
    private readonly string _directory;
    private readonly Dictionary<string,ArtworkItem> _items;
    public ArtworkGallery(AmmoLibrary library)
    {
        _directory=Path.Combine(Path.GetDirectoryName(library.DirectoryPath)!,"AmmoArtwork");
        var manifest=ArtworkManifest.Validate(_directory);
        using(var source=File.OpenRead(Path.Combine(library.DirectoryPath,"sources","items.json")))
            if(Convert.ToHexStringLower(SHA256.HashData(source))!=manifest.MetadataSha256)
                throw new InvalidDataException("Artwork provenance differs from captured metadata");
        foreach(var row in manifest.Items)
            if(!library.Snapshot.Items.Any(i=>i.ItemId==row.ItemId && i.Code==row.Code && i.Calibre==row.Calibre && i.PenetrationApplicable))
                throw new InvalidDataException("Display artwork differs from the ammunition identity");
        _items=manifest.Items.Where(i=>i.Status=="downloaded").ToDictionary(i=>i.ItemId,StringComparer.Ordinal);
    }

    public ImageSource? Load(string itemId)
    {
        if(!_items.TryGetValue(itemId,out var item)) return null;
        var decoded=ReferenceImageDecoder.DecodeAlpha(File.ReadAllBytes(Path.Combine(_directory,item.Path!)));
        if(decoded.Width!=512 || decoded.Height!=512) throw new InvalidDataException("Artwork dimensions do not match manifest");
        byte[] pixels=decoded.Rgba;
        for(int n=0;n<pixels.Length;n+=4) (pixels[n],pixels[n+2])=(pixels[n+2],pixels[n]);
        // Retain all 512x512 source pixels; WPF performs only the final display
        // scaling. Frozen images are loaded lazily by visible virtualised rows.
        var image=BitmapSource.Create(512,512,96,96,PixelFormats.Bgra32,null,pixels,512*4);
        image.Freeze();return image;
    }
}
