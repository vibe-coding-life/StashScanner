using System.Text.Json;
using System.Text.RegularExpressions;
using StashLens.Models;

namespace StashLens.Recognition;

/// <summary>Packets have their own image/ID but inherit stats from an exact contained-round ID.</summary>
public static class AmmoPackRegistry
{
    public static IReadOnlyList<VerifiedAmmoItem> ParseItems(JsonElement items,JsonElement english,
        IReadOnlyList<VerifiedAmmoItem> loose)
    {
        var byId=loose.ToDictionary(i=>i.ItemId,StringComparer.Ordinal);
        var output=new List<VerifiedAmmoItem>();
        foreach(var field in items.EnumerateObject())
        {
            var item=field.Value;
            if(item.ValueKind!=JsonValueKind.Object || !item.TryGetProperty("types",out var types)
                || types.ValueKind!=JsonValueKind.Array || !types.EnumerateArray().Any(t=>t.ValueKind==JsonValueKind.String && t.GetString()=="ammoBox")) continue;
            // Containers without a single validated round are deliberately excluded.
            // Their omission cannot establish loose-round name uniqueness.
            if(!item.TryGetProperty("containsItems",out var contents) || contents.ValueKind!=JsonValueKind.Array
                || contents.GetArrayLength()!=1) continue;
            var content=contents[0];
            if(!Text(content,"item",out var ammoId) || !byId.TryGetValue(ammoId,out var ammo)
                || !Number(content,"count",out int count) || count is < 1 or > 1000
                || !Text(item,"id",out var id) || id!=field.Name
                || !Text(item,"name",out var nameKey) || nameKey!=id+" Name"
                || !Text(item,"shortName",out var codeKey) || codeKey!=id+" ShortName"
                || !Text(english,nameKey,out var name) || !name.Contains("ammo pack",StringComparison.OrdinalIgnoreCase)
                || !Text(english,codeKey,out var code) || AmmoCatalog.Normalize(code)!=AmmoCatalog.Normalize(ammo.Code)
                || !Number(item,"width",out int width) || width is not (1 or 2)
                || !Number(item,"height",out int height) || height!=1) continue;
            string image=Text(item,"gridImageLink",out var url)?url:"";
            if(image.Length>0 && !ApprovedImage(id,image)) continue;
            output.Add(new(id,code,ammo.Calibre,ammo.Penetration,name,image,width,height,
                ContentsAmmoItemId:ammoId,PackCount:count,PenetrationApplicable:ammo.PenetrationApplicable));
        }
        Validate(output,loose);
        return output.ToArray();
    }

    public static void Validate(IEnumerable<VerifiedAmmoItem> packs,IReadOnlyList<VerifiedAmmoItem> loose)
    {
        var byId=loose.ToDictionary(i=>i.ItemId,StringComparer.Ordinal);
        var ids=new HashSet<string>(byId.Keys,StringComparer.Ordinal);
        foreach(var p in packs)
            if(p is null || !Id(p.ItemId) || !ids.Add(p.ItemId) || !Id(p.ContentsAmmoItemId)
                || !byId.TryGetValue(p.ContentsAmmoItemId,out var round) || round.IsPack
                || p.Calibre!=round.Calibre || p.Penetration!=round.Penetration
                || AmmoCatalog.Normalize(p.Code)!=AmmoCatalog.Normalize(round.Code)
                || string.IsNullOrWhiteSpace(p.FullName) || !p.FullName.Contains("ammo pack",StringComparison.OrdinalIgnoreCase)
                || p.FullName.Any(char.IsControl) || p.PackCount is < 1 or > 1000
                || p.Width is not (1 or 2) || p.Height!=1
                || p.GridImageUrl is null || p.GridImageUrl.Length>0 && !ApprovedImage(p.ItemId,p.GridImageUrl))
                throw new InvalidDataException("Invalid exact packet-to-round identity");
    }

    // The dated fallback is attributed independently from current network/cache data.
    public static IReadOnlyList<VerifiedAmmoItem> LoadDated(string path)
        => ReadDated(path).Packs;

    public static IReadOnlyList<VerifiedAmmoItem> LoadDatedVisualItems(string path)
    {
        var registry=ReadDated(path);
        return registry.Rounds.Concat(registry.Packs).ToArray();
    }

    private static DatedRegistry ReadDated(string path)
    {
        var registry=JsonSerializer.Deserialize<DatedRegistry>(File.ReadAllText(path),HybridRecognizer.JsonOptions)
            ?? throw new InvalidDataException("Empty dated packet registry");
        if(registry.Mode!="PvE" || registry.Source!="https://github.com/TarkovLab/TarkovData/blob/d7a9d4167fc48d5477fa23af06792ecb74b9ee32/jobs/raw/pve_items.json"
            || registry.CapturedAt!=new DateTimeOffset(2026,7,31,22,4,51,TimeSpan.Zero)
            || registry.Rounds is null || registry.Packs is null || registry.Rounds.Length is < 1 or > 1000
            || registry.Packs.Length>1000 || registry.Rounds.Any(r=>!Id(r.ItemId) || r.IsPack
                || string.IsNullOrWhiteSpace(r.Code) || AmmoCatalog.Normalize(r.Code).Length==0
                || string.IsNullOrWhiteSpace(r.FullName) || r.Penetration is < 0 or > 1000
                || string.IsNullOrWhiteSpace(r.Calibre))) throw new InvalidDataException("Invalid dated registry scope");
        Validate(registry.Packs,registry.Rounds);
        return registry;
    }

    private sealed record DatedRegistry(string Mode,string Source,DateTimeOffset CapturedAt,
        VerifiedAmmoItem[] Rounds,VerifiedAmmoItem[] Packs);
    private static bool Id(string? id)=>Regex.IsMatch(id??"","^[a-f0-9]{24}$");
    private static bool ApprovedImage(string id,string url)=>Uri.TryCreate(url,UriKind.Absolute,out var uri)
        && uri.Scheme=="https" && uri.Host=="assets.tarkov.dev" && uri.IsDefaultPort
        && uri.UserInfo.Length==0 && uri.Query.Length==0 && uri.Fragment.Length==0
        && new[]{"png","webp","jpg"}.Any(ext=>uri.AbsolutePath==$"/{id}-grid-image.{ext}");
    private static bool Text(JsonElement item,string field,out string text)
    {
        text="";
        if(!item.TryGetProperty(field,out var value) || value.ValueKind!=JsonValueKind.String) return false;
        text=value.GetString()??"";return !string.IsNullOrWhiteSpace(text) && !text.Any(char.IsControl);
    }
    private static bool Number(JsonElement item,string field,out int number)
    { number=0;return item.TryGetProperty(field,out var value) && value.ValueKind==JsonValueKind.Number && value.TryGetInt32(out number); }
}
