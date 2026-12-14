using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using StashLens.Models;

namespace StashLens.Recognition;

public sealed record LibraryEft(string Category,JsonElement Row,string PhotoPath,string PhotoUrl);
public sealed record LibraryRound(string ItemId,string Code,string FullName,string Calibre,int Penetration,
    string AmmoType,JsonElement Stats,LibraryEft? Eft,JsonElement Kappa,string? BasePath,string? GridPath,string? IconPath,
    JsonElement Market=default);
public sealed record ArmorRatingBadge(string Text,string Color,int ArmorClass,int Grade,string Description);

/// <summary>A dated, local factual catalog with actual downloaded reference images.</summary>
public sealed class AmmoLibrary
{
    private sealed record LibraryDocument(int Schema,DateTimeOffset CapturedAt,string Mode,LibraryRound[] Rounds);
    private sealed record ManifestFile(string Path,long Bytes,string Sha256);
    private sealed record LibraryManifest(int Schema,DateTimeOffset CapturedAt,ManifestFile[] Files);
    private readonly string _directory;
    private readonly HashSet<string> _files;
    private readonly Lazy<InventoryFontOcr> _titleFont;
    public string DirectoryPath=>_directory;
    public AmmoMetadataSnapshot Snapshot {get;}
    public IReadOnlyList<LibraryRound> Rounds {get;}
    public DateTimeOffset CapturedAt=>Snapshot.RetrievedAt;

    private AmmoLibrary(string directory,HashSet<string> files,AmmoMetadataSnapshot snapshot,LibraryRound[] rounds)
    { _directory=directory;_files=files;Snapshot=snapshot;Rounds=Array.AsReadOnly(rounds);_titleFont=new(BuildTitleFont); }

    public static AmmoLibrary Load(string directory)
    {
        string manifestPath=Path.Combine(directory,"manifest.json");
        if(!File.Exists(manifestPath) || new FileInfo(manifestPath).Length>2*1024*1024)
            throw new InvalidDataException("Ammunition library manifest is missing or oversized");
        var manifest=JsonSerializer.Deserialize<LibraryManifest>(File.ReadAllBytes(manifestPath),HybridRecognizer.JsonOptions)
            ?? throw new InvalidDataException("Invalid ammunition library manifest");
        if(manifest.Schema!=1 || manifest.Files is null || manifest.Files.Length is <1 or >5000
            || manifest.CapturedAt> DateTimeOffset.UtcNow.AddMinutes(5)
            || manifest.Files.Sum(f=>Math.Max(0,f.Bytes))>256L*1024*1024)
            throw new InvalidDataException("Unsupported ammunition library size or version");
        var files=new HashSet<string>(StringComparer.Ordinal);
        foreach(var file in manifest.Files)
        {
            if(!files.Add(file.Path) || file.Bytes is <0 or >64*1024*1024 || file.Sha256.Length!=64)
                throw new InvalidDataException("Invalid or duplicate ammunition library file");
            string path=SafePath(directory,file.Path);
            if(!File.Exists(path) || new FileInfo(path).Length!=file.Bytes)
                throw new InvalidDataException("Ammunition library file missing or incomplete: "+file.Path);
            using var stream=File.OpenRead(path);
            if(!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(file.Sha256,StringComparison.Ordinal))
                throw new InvalidDataException("Ammunition library checksum mismatch: "+file.Path);
        }
        foreach(string required in new[]{"catalog.json","snapshot.json","grid-references.json","masked-references.json"})
            if(!files.Contains(required)) throw new InvalidDataException("Required ammunition library file missing: "+required);
        var catalog=JsonSerializer.Deserialize<LibraryDocument>(File.ReadAllBytes(Path.Combine(directory,"catalog.json")),HybridRecognizer.JsonOptions)
            ?? throw new InvalidDataException("Invalid ammunition library catalog");
        var snapshot=AmmoMetadataService.LoadCache(Path.Combine(directory,"snapshot.json"));
        if(catalog.Schema!=1 || catalog.Mode!="PvP" || catalog.CapturedAt!=manifest.CapturedAt
            || snapshot.RetrievedAt!=catalog.CapturedAt || catalog.Rounds is null
            || catalog.Rounds.Length!=snapshot.Items.Count || snapshot.Items.Count==0
            || catalog.Rounds.Select(r=>r.ItemId).Distinct(StringComparer.Ordinal).Count()!=catalog.Rounds.Length)
            throw new InvalidDataException("Ammunition library identity scope is inconsistent");
        foreach(var row in catalog.Rounds)
        {
            var item=snapshot.Items.SingleOrDefault(i=>i.ItemId==row.ItemId);
            if(item is null || item.Code!=row.Code || item.Calibre!=row.Calibre || item.FullName!=row.FullName
                || item.Penetration!=row.Penetration || row.Kappa.GetProperty("item").GetProperty("id").GetString()!=item.ItemId
                || row.Kappa.GetProperty("penetrationPower").GetInt32()!=item.Penetration)
                throw new InvalidDataException("Ammunition chart and item identities disagree");
            foreach(string? photo in new[]{row.BasePath,row.GridPath,row.IconPath,row.Eft?.PhotoPath})
                if(photo is not null && !files.Contains(photo)) throw new InvalidDataException("Unbound ammunition photo path");
        }
        return new(directory,files,snapshot,catalog.Rounds);
    }

    public IReadOnlyList<IconReference> GridReferences(IEnumerable<VerifiedAmmoItem> items)
        =>ReferenceBootstrap.LoadCache(Path.Combine(_directory,"grid-references.json"),items);
    public IReadOnlyList<MaskedIconReference> MaskedReferences(IEnumerable<VerifiedAmmoItem> items)
        =>MaskedReferenceBootstrap.LoadCache(Path.Combine(_directory,"masked-references.json"),items);

    public InventoryFontOcr TitleFont()=>_titleFont.Value;
    private InventoryFontOcr BuildTitleFont()
    {
        var training=new List<FontTrainingTile>();
        foreach(var row in Rounds)
        {
            string? path=row.GridPath is null?null:Path.ChangeExtension(row.GridPath,".png").Replace('\\','/');
            if(path is null||!_files.Contains(path))continue;
            var image=ReferenceImageDecoder.DecodeAlpha(File.ReadAllBytes(SafePath(_directory,path)));
            if(image.Width!=64||image.Height!=64)continue;
            var rgb=new byte[62*62*3];
            for(int y=0;y<62;y++)for(int x=0;x<62;x++)for(int c=0;c<3;c++)rgb[(y*62+x)*3+c]=image.Rgba[((y+1)*64+x+1)*4+c];
            training.Add(new(new(62,62,rgb),row.Code,"checksum-verified source caption: "+row.ItemId+"; "+path));
        }
        return InventoryFontOcr.Train(training);
    }

    public string? PreviewPath(LibraryRound row)
    {
        foreach(string? raw in new[]{row.Eft?.PhotoPath,row.BasePath,row.IconPath})
        {
            if(raw is null) continue;
            string relative=Path.ChangeExtension(raw,".png").Replace('\\','/');
            if(_files.Contains(relative)) return SafePath(_directory,relative);
        }
        return null;
    }

    public ArmorRatingBadge? Rating(string? code,string? calibre,int? penetration,int armorClass)
    {
        if(code is null || calibre is null || penetration is null || armorClass is <1 or >6) return null;
        var rows=Rounds.Where(r=>AmmoCatalog.Normalize(r.Code)==AmmoCatalog.Normalize(code)
            && r.Calibre==calibre && r.Penetration==penetration).ToArray();
        if(rows.Length==0 || rows.Any(r=>!Snapshot.Items.Single(i=>i.ItemId==r.ItemId).PenetrationApplicable)) return null;
        var grades=new List<int>();
        foreach(var row in rows)
        {
            if(row.Eft is null || !row.Eft.Row.TryGetProperty("class"+armorClass,out var value)
                || !int.TryParse(value.ValueKind==JsonValueKind.String?value.GetString():value.GetRawText(),out int grade)
                || grade is <0 or >6) return null;
            grades.Add(grade);
        }
        if(grades.Distinct().Count()!=1) return null;
        int selected=grades[0];
        return new($"Tier {selected+1}",ArmorRatingColors.Hex(selected),armorClass,selected,
            $"EFT Ammo guideline vs armour class {armorClass}: {selected}/6 ({ArmorRatingColors.Label(selected)}). Captured {CapturedAt:yyyy-MM-dd}.");
    }

    public static IReadOnlyList<T> PreferNewer<T>(IEnumerable<T> bundled,IEnumerable<T> current,
        Func<T,string?> id,Func<T,string?> source)
        =>bundled.Concat(current).Where(r=>id(r) is not null).GroupBy(r=>id(r)!,StringComparer.Ordinal)
            .Select(g=>g.OrderByDescending(r=>SourceDate(source(r))).First()).ToArray();

    private static DateTimeOffset SourceDate(string? source)
    {
        string? field=(source??"").Split(';').Select(p=>p.Trim()).FirstOrDefault(p=>p.StartsWith("retrieved_utc=",StringComparison.Ordinal));
        return DateTimeOffset.TryParse(field?["retrieved_utc=".Length..],CultureInfo.InvariantCulture,
            DateTimeStyles.None,out var date)?date:DateTimeOffset.MinValue;
    }

    private static string SafePath(string root,string relative)
    {
        if(string.IsNullOrWhiteSpace(relative) || relative.Contains(':') || Path.IsPathRooted(relative)
            || relative.Split('/','\\').Any(p=>p is ".." or "." or "")) throw new InvalidDataException("Invalid library path");
        string full=Path.GetFullPath(Path.Combine(root,relative));
        if(!full.StartsWith(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar,Path.AltDirectorySeparatorChar)
            +Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Library path escapes its root");
        return full;
    }
}

public static class ArmorRatingColors
{
    private static readonly string[] Palette=["#cf0b04","#dc3b07","#ea6b0a","#f99d10","#c0b825","#87d43d","#4cf057"];
    private static readonly string[] Labels=["Pointless","It's possible, but…","Magdump only","Slightly effective","Effective","Very effective","Basically ignores"];
    public static string Hex(int grade)=>grade is >=0 and <=6?Palette[grade]:throw new ArgumentOutOfRangeException(nameof(grade));
    public static string Label(int grade)=>grade is >=0 and <=6?Labels[grade]:throw new ArgumentOutOfRangeException(nameof(grade));
}
