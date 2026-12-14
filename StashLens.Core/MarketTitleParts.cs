using System.Drawing;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public sealed record MarketTitleParts(Rectangle Band,Rectangle Calibre,IReadOnlyList<MarketWord> Words)
{
    public static MarketTitleParts? Locate(Rectangle region,IReadOnlyList<MarketWord> pageWords,Size size,IReadOnlyList<VerifiedAmmoItem>? registry=null)
    {
        var prefixes=(registry??[]).Select(i=>MarketRecognition.Normalize(i.FullName.Split(' ')[0])).ToHashSet(StringComparer.Ordinal);
        var candidates=pageWords.Where(w=>w.Scope=="page" && w.Bounds.Left>=region.Left && w.Bounds.Right<=region.Right
            && w.Bounds.Top>=region.Top-2 && w.Bounds.Top<region.Bottom && (MarketRecognition.LooksLikeCalibre(w.Text) || prefixes.Contains(MarketRecognition.Normalize(w.Text))))
            .OrderBy(w=>w.Bounds.Top).ThenBy(w=>w.Bounds.Left).ToArray();
        if(candidates.Length==0) return null;
        var first=candidates[0];
        var same=pageWords.Where(w=>w.Scope=="page" && w.InputIdentity==first.InputIdentity && w.Bounds.Left>=first.Bounds.Left
            && w.Bounds.Right<=region.Right && Math.Abs(w.Bounds.Top-first.Bounds.Top)<=Math.Max(2,first.Bounds.Height*.35))
            .OrderBy(w=>w.Bounds.Left).ToArray();
        if(same.Length<2) return null;
        var heights=same.Select(w=>w.Bounds.Height).Order().ToArray();int height=heights[(heights.Length-1)/2];
                int WordBottom(MarketWord word)
        {
            var matches=pageWords.Where(w=>w.Scope=="page" && Math.Abs(w.Bounds.Left-word.Bounds.Left)<=Math.Max(2,height*.2)
                && Math.Abs(w.Bounds.Top-word.Bounds.Top)<=2 && Math.Abs(w.Bounds.Width-word.Bounds.Width)<=Math.Max(3,height*.5))
                .Select(w=>w.Bounds.Bottom).Append(word.Bounds.Bottom).Order().ToArray();
            int bottom=matches[^1]-matches[0]<=height*.45?matches[^1]:matches[0];
            return Math.Min(bottom,first.Bounds.Top+(int)Math.Ceiling(height*1.5));
        }
        int bottom=Math.Min(size.Height,same.Max(WordBottom)+1);
        var band=Rectangle.FromLTRB(Math.Max(0,first.Bounds.Left-2),Math.Max(0,first.Bounds.Top-1),
            Math.Min(size.Width,same.Max(w=>w.Bounds.Right)+2),bottom);
        Rectangle Clip(Rectangle b)=>Rectangle.FromLTRB(Math.Max(0,b.Left-1),band.Top,Math.Min(size.Width,b.Right+1),band.Bottom);
        return new(band,Clip(first.Bounds),same.Skip(1).Select(w=>w with {Bounds=Clip(w.Bounds)}).ToArray());
    }

    // Format proposals come from all records of the observed calibre. They allow
    // every digit, not the expected number, and never serve as recognition evidence.
    public static string? CodeAlphabet(string observed,string calibreText,IEnumerable<VerifiedAmmoItem> registry)
    {
        var items=registry.ToArray();
        string? numeric=NumericCodeAlphabet(observed,calibreText,items);
        if(numeric is not null) return numeric;
        string calibre=MarketRecognition.Normalize(calibreText);
        var family=items.Where(i=>!i.IsPack && MarketRecognition.Normalize(i.FullName.Split(' ')[0])==calibre).ToArray();
        return family.Length>0 && family.All(i=>!i.FullName[(i.FullName.IndexOf(' ')+1)..].Any(char.IsAsciiDigit))
            ?"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz":null;
    }

    public static string? NumericCodeAlphabet(string observed,string calibreText,IEnumerable<VerifiedAmmoItem> registry)
    {
        string calibre=MarketRecognition.Normalize(calibreText);
        var codes=registry.Where(i=>!i.IsPack && MarketRecognition.Normalize(i.FullName.Split(' ')[0])==calibre)
            .Select(i=>i.Code.ToUpperInvariant()).Distinct().ToArray();
        foreach(string code in codes)
        {
            var match=Regex.Match(code,@"^([A-Z]{1,5})[0-9]+$");
            if(!match.Success) continue;
            string prefix=match.Groups[1].Value;
            string raw=observed.Trim().ToUpperInvariant();
            if(!raw.StartsWith(prefix,StringComparison.Ordinal) || raw.Length<=prefix.Length
                || raw[prefix.Length..].Any(c=>!char.IsAsciiDigit(c) && !"OQDBISZG@".Contains(c))) continue;
            // Do not remove suffix letters from M855A1 or another registered format.
            if(codes.Where(c=>c.StartsWith(prefix,StringComparison.Ordinal)).Any(c=>!Regex.IsMatch(c,"^"+prefix+"[0-9]+$"))) continue;
            return prefix+"0123456789";
        }
        return null;
    }
}
