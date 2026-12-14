using System.Drawing;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public sealed record ItemMatch(ItemQuote? Item,string Reason,Rectangle Bounds);

/// <summary>Visible names only. No icon guesses, substring completion or price-based identity.</summary>
public static class ItemRecognition
{
    public static string Normalize(string text)=>Regex.Replace(text.Replace('@','0').ToUpperInvariant(),"[^A-Z0-9]","");
    // Image-backed recovery is separate from the two confident exact-name path.
    // Low-confidence full tooltip text and clipped short labels need a
    // unique image lead, two native inputs, and the complete canonical alternatives.
    public static ItemMatch MatchImageEvidence(IEnumerable<MarketWord> observations,IReadOnlyList<ItemQuote> items,ItemQuote candidate,double score,double margin)
    {
        if(score<.90||margin<.02)return new(null,"Image evidence is not sufficiently distinct",Rectangle.Empty);
        var words=observations.Where(w=>!string.IsNullOrWhiteSpace(w.InputIdentity)).ToArray();
        string full=Normalize(candidate.Name),shortName=Normalize(candidate.ShortName);
        var hits=new List<MarketWord>();
        foreach(var w in words)
        {
            string text=Normalize(w.Text);bool tooltip=w.Scope=="item-tooltip";
            bool exact=text==(tooltip?full:shortName);
            bool Prefix(string key)=>key.Length-text.Length is 1 or 2&&text.Length>=6&&key.Length>=8&&!key.Any(char.IsDigit)
                &&key.Take(text.Length).Zip(text,(a,b)=>a==b?0:1).Sum()<=1;
            bool clipped=!tooltip&&!text.Any(char.IsDigit)&&Prefix(shortName)
                &&items.Count(i=>Prefix(Normalize(i.ShortName)))==1;
            if((exact&&w.Confidence>=(tooltip?.45:.85)||clipped&&w.Confidence>=.85))hits.Add(w);
        }
        foreach(var hit in hits)
        {
            bool conflict=words.Any(w=>w.Confidence>=.45&&w.Bounds.IntersectsWith(hit.Bounds)&&
                (Normalize(w.Text).StartsWith(full,StringComparison.Ordinal)&&Normalize(w.Text).Length>full.Length
                 ||Normalize(w.Text)!=Normalize(candidate.Name)&&Normalize(w.Text).StartsWith(shortName,StringComparison.Ordinal)&&Normalize(w.Text).Length>shortName.Length
                 ||Normalize(w.Text)!=full&&Normalize(w.Text)!=shortName&&items.Any(other=>other.Id!=candidate.Id&&(Normalize(w.Text)==Normalize(other.Name)||Normalize(w.Text)==Normalize(other.ShortName)))));
            if(!conflict&&hits.Any(other=>other.InputIdentity!=hit.InputIdentity&&other.Bounds.IntersectsWith(hit.Bounds)&&(hit.Scope!="item-tooltip"||Math.Max(hit.Confidence,other.Confidence)>=.60)))
                return new(candidate,"Distinct full-resolution image and two native name readings",hit.Bounds);
        }
        return new(null,"Image and native names do not confirm one identity",Rectangle.Empty);
    }
    public static ItemMatch Match(IEnumerable<MarketWord> observations,IReadOnlyList<ItemQuote> items,Point cursor,bool inspection,ItemNameIndex? index=null)
    {
        if(index is not null&&!ReferenceEquals(index.Items,items))throw new ArgumentException("Item name index belongs to another catalogue",nameof(index));
        var names=index?.Names??ItemNameIndex.BuildNames(items);
        var candidates=new List<(ItemQuote Item,bool Full,Rectangle Bounds,string Input)>();
        foreach(var input in observations.Where(w=>w.Confidence>=0&&w.Confidence<=1&&!string.IsNullOrWhiteSpace(w.InputIdentity)).GroupBy(w=>w.InputIdentity))
        {
            var rows=new List<List<MarketWord>>();
            foreach(var word in input.OrderBy(w=>w.Bounds.Top))
            {
                var row=rows.FirstOrDefault(r=>Math.Abs(r[0].Bounds.Top-word.Bounds.Top)<=Math.Max(3,word.Bounds.Height*.4));
                if(row is null) rows.Add([word]);else row.Add(word);
            }
            foreach(var row in rows)
            {
                var ordered=row.OrderBy(w=>w.Bounds.Left).ToArray();
                for(int start=0;start<ordered.Length;start++)
                {
                    string text="";var bounds=ordered[start].Bounds;
                    for(int end=start;end<Math.Min(ordered.Length,start+20);end++)
                    {
                        if(end>start && ordered[end].Bounds.Left-ordered[end-1].Bounds.Right>Math.Max(22,bounds.Height*2.5)) break;
                        text+=Normalize(ordered[end].Text);bounds=Rectangle.Union(bounds,ordered[end].Bounds);
                        if((start==0||ordered[start].Bounds.Left-ordered[start-1].Bounds.Right>Math.Max(22,bounds.Height*2.5))
                            && (end==ordered.Length-1||ordered[end+1].Bounds.Left-ordered[end].Bounds.Right>Math.Max(22,bounds.Height*2.5))
                            && ordered.Skip(start).Take(end-start+1).All(w=>w.Confidence>=.85)
                            && names.TryGetValue(text,out var found) && (text.Length>=3||ordered.Skip(start).Take(end-start+1).All(w=>w.Scope=="item-title"||w.Scope=="item-grid-title")) && (!inspection||found.Full)
                            && !new[]{"AMMO","TASKS","OVERALL","SEARCH","SKILLS","BACK","TOTAL","FLEA"}.Contains(text))
                            candidates.Add((found.Item,found.Full,bounds,input.Key));
                    }
                }
            }
        }
        double Distance(Rectangle b)=>Math.Sqrt(Math.Pow(Math.Max(0,Math.Max(b.Left-cursor.X,cursor.X-b.Right)),2)
            +Math.Pow(Math.Max(0,Math.Max(b.Top-cursor.Y,cursor.Y-b.Bottom)),2));
        bool SamePlace(Rectangle a,Rectangle b)=>a.IntersectsWith(b)&&Math.Abs(a.Top-b.Top)<=Math.Max(a.Height,b.Height);
        var confirmed=candidates.Where(c=>candidates.Any(other=>other.Item.Id==c.Item.Id&&other.Input!=c.Input&&SamePlace(c.Bounds,other.Bounds))
                &&!candidates.Any(other=>other.Item.Id!=c.Item.Id&&SamePlace(c.Bounds,other.Bounds)))
            .GroupBy(c=>c.Item.Id).Select(g=>new{Item=g.First().Item,Full=g.Any(c=>c.Full),Bounds=g.OrderBy(c=>Distance(c.Bounds)).First().Bounds}).ToArray();
        if(inspection)
        {
            var full=confirmed.Where(c=>c.Full).ToArray();
            return full.Length==1?new(full[0].Item,"Two exact native inspection-name reads",full[0].Bounds):
                new(null,full.Length==0?"No complete inspection name confirmed":"Multiple item names visible; use hover mode or select the item manually",Rectangle.Empty);
        }
        var near=confirmed.Where(c=>Distance(c.Bounds)<=Math.Max(90,c.Bounds.Height*9)).OrderBy(c=>Distance(c.Bounds)).ToArray();
        if(near.Length==0) return new(null,"No item name confirmed near cursor. Open its inspection window or search the library.",Rectangle.Empty);
        if(near.Length>1 && Math.Abs(Distance(near[0].Bounds)-Distance(near[1].Bounds))<20)
            return new(null,"Nearby item names are ambiguous; no price selected",Rectangle.Empty);
        return new(near[0].Item,"Two exact native name reads near cursor",near[0].Bounds);
    }
}
