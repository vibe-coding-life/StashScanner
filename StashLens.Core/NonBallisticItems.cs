using StashLens.Models;

namespace StashLens.Recognition;

/// <summary>Excluded item classes never receive ammo recommendations, including saved overrides.</summary>
public static class NonBallisticItems
{
    // Exact English short names from the complete tarkov.dev item/English capture
    // dated 2026-11-14. Independent IDs/provenance are in the release report.
    private static readonly HashSet<string> ExternalIgnoredLabels=new(new[]{
        "Flare","RGD-5","F-1","M67","Zarya","RDG-2B","VOG-17","VOG-25","M18",
        "RGN","RGO","M7290","V40","F-1 RD","CS gas","RDA-78","RDA-68","ShG-2","RShG-2"
    }.Select(AmmoCatalog.Normalize),StringComparer.Ordinal);

    public static bool IsExcluded(AmmoEntry entry)=>!entry.PenetrationApplicable
        || entry.Calibre is "26x75" or "40x46" or "40mm VOG" or "20x1"
        || entry.Calibre=="23x75" && AmmoCatalog.Normalize(entry.Code) is "STAR" or "ZVEZDA";

    public static string? StrongIgnoredLabel(IReadOnlyList<OcrReading> readings,IEnumerable<AmmoEntry> entries,double minimumConfidence)
    {
        var catalog=entries.ToArray();
        var ballistic=catalog.Where(e=>!IsExcluded(e)).Select(e=>AmmoCatalog.Normalize(e.Code)).ToHashSet(StringComparer.Ordinal);
        var ignored=catalog.Where(IsExcluded).Select(e=>AmmoCatalog.Normalize(e.Code)).Concat(ExternalIgnoredLabels).ToHashSet(StringComparer.Ordinal);
        var native=readings.Where(r=>r.Pass is not ("font-dictionary" or "glyph-dictionary")
            && !r.Pass.Contains("dictionary",StringComparison.Ordinal) && r.Confidence>=Math.Max(.90,minimumConfidence)).ToArray();
        if(native.Any(r=>ballistic.Contains(AmmoCatalog.Normalize(r.Text)))) return null;
        return native.GroupBy(r=>AmmoCatalog.Normalize(r.Text)).Where(g=>ignored.Contains(g.Key) && !ballistic.Contains(g.Key)
            && g.Select(r=>r.InputIdentity??"unrecorded input").Distinct(StringComparer.Ordinal).Count()>=2)
            .Select(g=>g.Key).FirstOrDefault();
    }

    public static SlotResult Apply(SlotResult result,IEnumerable<AmmoEntry> entries,double minimumConfidence)
    {
        var catalog=entries.ToArray();
        bool identified=result.Code is not null && result.Calibre is not null
            && catalog.Any(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(result.Code) && e.Calibre==result.Calibre && IsExcluded(e));
        string? label=StrongIgnoredLabel(result.Readings,catalog,minimumConfidence);
        return identified || label is not null?result with {
            Decision=AmmoDecision.Unknown,Penetration=null,PlausibleAmmo=false,
            Reason="Ignored item: grenade, flare, explosive or support projectile"
        }:result;
    }
}
