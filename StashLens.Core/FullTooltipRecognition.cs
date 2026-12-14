using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public sealed record TooltipNativeRead(MarketWord Line,IReadOnlyList<MarketWord> Words);

public static class FullTooltipRecognition
{
    public static bool HasConflict(ItemQuote item,IReadOnlyList<TooltipNativeRead> reads,IReadOnlyList<ItemQuote> items)
    {
        string key=ItemRecognition.Normalize(item.Name);
        string Digits(string text)=>Regex.Replace(ItemRecognition.Normalize(text),"[^0-9]","");
        return reads.Any(r=>
        {
            string text=ItemRecognition.Normalize(r.Line.Text);
            if(text==key)return false;
            var numeric=r.Words.Where(w=>Digits(w.Text).Length>0).ToArray();
            return r.Line.Confidence>=.85&&(text.StartsWith(key,StringComparison.Ordinal)&&text.Length>key.Length
                ||items.Any(i=>i.Id!=item.Id&&ItemRecognition.Normalize(i.Name)==text))
                ||numeric.Length>0&&numeric.All(w=>w.Confidence>=.85)&&Digits(text)!=Digits(key);
        });
    }
    public static ItemMatch Match(IReadOnlyList<TooltipNativeRead> reads,IReadOnlyList<ItemQuote> items,ItemNameIndex? index=null)
    {
        if(index is not null&&!ReferenceEquals(index.Items,items))throw new ArgumentException("Item name index belongs to another catalogue",nameof(index));
        index??=new ItemNameIndex(items);var names=index.FullNames;
        foreach(var group in reads.GroupBy(r=>ItemRecognition.Normalize(r.Line.Text)))
        {
            if(!names.TryGetValue(group.Key,out var item)||group.Key.Length<12||group.Select(r=>r.Line.InputIdentity).Distinct().Count()<2)continue;
            string shortName=ItemRecognition.Normalize(item.ShortName);
            if(HasConflict(item,reads,items))continue;
            // The full string is observed twice, including every numeral. Its
            // unique short-name word must ALSO be confidently read in both inputs.
            // These are bundled observations per input, never extra independent votes.
            var anchors=group.SelectMany(r=>r.Words.Where(w=>ItemRecognition.Normalize(w.Text)==shortName&&w.Confidence>=.85)
                .Select(w=>w with {InputIdentity=r.Line.InputIdentity,Scope="item-title"}))
                .GroupBy(w=>w.InputIdentity).Select(g=>g.MaxBy(w=>w.Confidence)!).ToArray();
            if(shortName.Length>=2&&index.Names.TryGetValue(shortName,out var unique)&&unique.Item.Id==item.Id)
            {
                var found=ItemRecognition.Match(anchors,items,group.First().Line.Bounds.Location,false,index);
                if(found.Item?.Id==item.Id)return new(item,"Two complete native tooltip names with a confident unique native name component",group.First().Line.Bounds);
            }
            // Some full names do not contain their abbreviated grid label (Docs),
            // and several variants share one label (Liberator). In BOTH complete
            // native inputs, confident whole words must jointly select exactly one
            // catalogue name. Weak words are retained in the full string/conflict
            // checks; they are never discarded to manufacture a matching name.
            var canonical=index.WordSets;
            var decisive=group.Where(r=>
            {
                var strong=r.Words.Where(w=>w.Confidence>=.85).Select(w=>ItemRecognition.Normalize(w.Text)).Where(t=>t.Length>=2).ToHashSet(StringComparer.Ordinal);
                return strong.Count>=2&&canonical.Count(c=>strong.IsSubsetOf(c.Words))==1&&strong.IsSubsetOf(ItemNameIndex.Tokens(item.Name));
            }).ToArray();
            if(decisive.Any(a=>decisive.Any(b=>a.Line.InputIdentity!=b.Line.InputIdentity&&a.Line.Bounds.IntersectsWith(b.Line.Bounds))))
                return new(item,"Two complete native tooltip names with independently decisive native words",group.First().Line.Bounds);
        }
        return new(null,"Tooltip components do not confirm a complete identity",System.Drawing.Rectangle.Empty);
    }
}
