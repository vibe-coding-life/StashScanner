using StashLens.Models;
namespace StashLens.Recognition;

/// <summary>Final recommendation consistency, after visual identity verification.</summary>
public static class AmmoRecommendationGuard
{
    public static SlotResult Apply(SlotResult result,IReadOnlyList<AmmoEntry> catalog,int threshold,IEnumerable<AmmoPreference>? preferences,double minimumConfidence)
    {
        if(result.Decision==AmmoDecision.Unknown||!result.PlausibleAmmo||result.Code is null||result.Calibre is null)return result;
        SlotResult Abstain(string reason)=>result with {Decision=AmmoDecision.Unknown,Code=null,Calibre=null,Penetration=null,Confidence=0,Reason=reason};
        var entries=catalog.Where(e=>AmmoCatalog.Normalize(e.Code)==AmmoCatalog.Normalize(result.Code)&&e.Calibre==result.Calibre).Distinct().ToArray();
        if(entries.Length!=1)return Abstain("Confirmed identity has conflicting statistics; no recommendation");
        var entry=entries[0];
        if(result.Decision==AmmoDecision.Sell&&result.Readings.Any(r=>!r.Pass.Contains("dictionary",StringComparison.Ordinal)&&r.Confidence>=Math.Max(.90,minimumConfidence)
            &&AmmoCatalog.Normalize(r.Text)!=AmmoCatalog.Normalize(entry.Code)&&catalog.Any(other=>AmmoCatalog.Normalize(other.Code)==AmmoCatalog.Normalize(r.Text)&&other.Penetration>=threshold&&!NonBallisticItems.IsExcluded(other))))
            return Abstain("Native title conflicts with a high-penetration round; no SELL recommendation");
        var preference=AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,preferences);
        if(entry.PenetrationDisputed)
            return preference==AmmoPreferenceMode.Default&&result.Decision==AmmoDecision.Sell
                ?Abstain("Penetration is unverified; no threshold-based SELL recommendation")
                :result with {Penetration=null,Reason=result.Reason+(preference==AmmoPreferenceMode.Blacklist?"; explicit ammo preference: SELL":"")};
        var decision=preference switch {AmmoPreferenceMode.Whitelist=>AmmoDecision.Keep,AmmoPreferenceMode.Blacklist=>AmmoDecision.Sell,_=>entry.Penetration>=threshold?AmmoDecision.Keep:AmmoDecision.Sell};
        return result with {Decision=decision,Penetration=entry.Penetration,Reason=result.Reason+(preference==AmmoPreferenceMode.Blacklist?"; explicit ammo preference: SELL":"")};
    }
}
