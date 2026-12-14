using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace StashLens.Recognition;

/// <summary>Lossless distribution archive; original library checksum/identity validation remains mandatory.</summary>
public static class AssetBundle
{
    public const string FileName="library.zip";
    public static string Resolve(string assets,string cacheDirectory)
    {
        string archive=Path.Combine(assets,FileName);
        if(!File.Exists(archive))
        {
            if(Directory.Exists(Path.Combine(assets,"AmmoLibrary"))) return assets;
            throw new FileNotFoundException("The ammunition library archive is missing. Extract the complete package.",archive);
        }
        using var source=File.OpenRead(archive);
        if(source.Length>96L*1024*1024) throw new InvalidDataException("Oversized asset archive");
        string hash=Convert.ToHexStringLower(SHA256.HashData(source));source.Position=0;
        using var zip=new ZipArchive(source,ZipArchiveMode.Read,true);
        if(zip.Entries.Count is <1 or >6000 || zip.Entries.Sum(e=>e.Length)>256L*1024*1024)
            throw new InvalidDataException("Invalid asset archive size");
        Directory.CreateDirectory(cacheDirectory);
        string target=Path.Combine(cacheDirectory,hash);
        string? invalid=null;
        if(Directory.Exists(target))
        {
            try {Validate(target,zip);return target;}
            catch(Exception error) when(error is InvalidDataException or IOException or JsonException)
            {invalid=target+".invalid-"+Guid.NewGuid().ToString("N");Directory.Move(target,invalid);}
        }
        string stage=Path.Combine(cacheDirectory,hash+".extract-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(stage);
        try
        {
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in zip.Entries)
            {
                if(entry.Length>64L*1024*1024 || entry.FullName.Contains(':') || entry.FullName.Contains('\\')
                    || Path.IsPathRooted(entry.FullName) || entry.FullName.Split('/').Any(p=>p is ".." or ".")
                    || !names.Add(entry.FullName)) throw new InvalidDataException("Invalid asset archive path");
                if(entry.FullName.EndsWith('/')) continue;
                string path=Path.GetFullPath(Path.Combine(stage,entry.FullName));
                if(!path.StartsWith(Path.GetFullPath(stage)+Path.DirectorySeparatorChar,StringComparison.Ordinal))
                    throw new InvalidDataException("Asset archive path escapes cache");
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var input=entry.Open();using var output=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
                input.CopyTo(output);
                if(output.Length!=entry.Length) throw new InvalidDataException("Truncated asset archive entry");
            }
            Validate(stage,zip);
            try {Directory.Move(stage,target);}
            catch(IOException) when(Directory.Exists(target)) {Validate(target,zip);}
            if(invalid is not null && Directory.Exists(invalid)) Directory.Delete(invalid,true);
            return target;
        }
        finally {if(Directory.Exists(stage)) Directory.Delete(stage,true);}
    }

    private static void Validate(string directory,ZipArchive zip)
    {
        foreach(string name in new[]{"AmmoLibrary/manifest.json","AmmoArtwork/manifest.json"})
        {
            var entry=zip.GetEntry(name)??throw new InvalidDataException("Asset manifest missing from archive");
            if(entry.Length>2*1024*1024) throw new InvalidDataException("Asset manifest oversized");
            using var expected=entry.Open();using var actual=File.OpenRead(Path.Combine(directory,name));
            if(!SHA256.HashData(expected).SequenceEqual(SHA256.HashData(actual)))
                throw new InvalidDataException("Cached asset manifest differs from the package");
        }
        _=AmmoLibrary.Load(Path.Combine(directory,"AmmoLibrary"));
        string gallery=Path.Combine(directory,"AmmoArtwork","manifest.json");
        if(!File.Exists(gallery)) throw new InvalidDataException("Artwork manifest missing from archive");
        ArtworkManifest.Validate(Path.GetDirectoryName(gallery)!);
    }
}
