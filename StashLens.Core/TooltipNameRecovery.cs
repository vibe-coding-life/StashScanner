using System.Drawing;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

/// <summary>Bounded letter-only recovery of complete near-cursor item tooltips; never ammo classification.</summary>
public static class TooltipNameRecovery
{
    public static IReadOnlyList<TooltipNativeRead> Bundle(IEnumerable<MarketWord> observations)
    {
        var result=new List<TooltipNativeRead>();MarketWord? line=null;var components=new List<MarketWord>();
        foreach(var word in observations)
        {
            if(word.Scope=="item-tooltip")
            {if(line is not null)result.Add(new(line,components.ToArray()));line=word;components.Clear();}
            else if(line is not null&&word.Scope=="item-tooltip-word"&&word.InputIdentity==line.InputIdentity&&line.Bounds.IntersectsWith(word.Bounds))components.Add(word);
        }
        if(line is not null)result.Add(new(line,components.ToArray()));
        return result;
    }
    public static bool HasReadableTooltip(IReadOnlyList<TooltipNativeRead> reads)=>reads.Any(r=>ItemRecognition.Normalize(r.Line.Text).Length>=8
        &&r.Words.Count>=2&&r.Words.Average(w=>w.Confidence)>=.60);
    public static bool HasWordExtensionConflict(ItemQuote item,IReadOnlyList<TooltipNativeRead> reads)
    {
        if(reads.Count==0)return false;
        string full=ItemRecognition.Normalize(item.Name);
        var fullWords=ItemNameIndex.Tokens(item.Name);var expected=new HashSet<string>(fullWords,StringComparer.Ordinal);expected.Add(ItemRecognition.Normalize(item.ShortName));
        return reads.Any(r=>ItemRecognition.Normalize(r.Line.Text)!=full&&r.Words.Any(w=>
        {
            string text=ItemRecognition.Normalize(w.Text);
            return w.Confidence>=.85&&!fullWords.Contains(text)&&expected.Any(t=>(t.Length>=3||t.Length==2&&t.Any(char.IsLetter)&&t.Any(char.IsDigit))
                &&text.Length>t.Length&&(text.StartsWith(t,StringComparison.Ordinal)||text.EndsWith(t,StringComparison.Ordinal)));
        }));
    }
    public static ItemMatch Match(IReadOnlyList<TooltipNativeRead> reads,IReadOnlyList<ItemQuote> items,ItemNameIndex? index=null)
    {
        index??=new ItemNameIndex(items);
        if(!ReferenceEquals(index.Items,items))throw new ArgumentException("Item name index belongs to another catalogue",nameof(index));
        if(reads.Select(r=>r.Line.InputIdentity).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().Take(2).Count()<2)
            return new(null,"Another distinct native tooltip input is required",Rectangle.Empty);
        var hits=new List<(ItemQuote Item,TooltipNativeRead Read)>();
        foreach(var read in reads)
        {
            if(string.IsNullOrWhiteSpace(read.Line.InputIdentity)||read.Words.Count==0||read.Words.Any(w=>w.Confidence is <0 or >1)
                ||read.Words.Average(w=>w.Confidence)<.80||read.Words.Any(w=>w.InputIdentity!=read.Line.InputIdentity||!read.Line.Bounds.IntersectsWith(w.Bounds)))continue;
            string text=ItemRecognition.Normalize(read.Line.Text),digits=new(text.Where(char.IsDigit).ToArray());
            if(string.Concat(read.Words.Select(w=>ItemRecognition.Normalize(w.Text)))!=text)continue;
            if(text.Length<12)continue;
            var tokens=Regex.Split(read.Line.Text,@"\s+").Select(ItemRecognition.Normalize).Where(t=>t.Length>0).ToArray();
            var ranked=index.RecoveryNames.Where(c=>Math.Abs(c.Key.Length-text.Length)<=2&&c.Digits==digits&&c.Tokens.Length==tokens.Length)
                .Select(c=>(c.Item,c.Key,c.Tokens,Distance:LetterDistance(text,c.Key))).Where(c=>c.Distance<=2)
                .Select(c=>(c.Item,c.Key,c.Tokens,Score:1-c.Distance/(double)Math.Max(text.Length,c.Key.Length)))
                .OrderByDescending(c=>c.Score).Take(2).ToArray();
            if(ranked.Length==0||ranked[0].Score<.88||ranked.Length>1&&ranked[0].Score-ranked[1].Score<.05)continue;
            var best=ranked[0];
            if(text!=best.Key&&(text.StartsWith(best.Key,StringComparison.Ordinal)||best.Key.StartsWith(text,StringComparison.Ordinal)||text.EndsWith(best.Key,StringComparison.Ordinal)))continue;
            // Align every original native word. Added words, changed numbers and
            // whole unobserved suffixes cannot be removed to make a title fit.
            if(tokens.Where((t,i)=>new string(t.Where(char.IsDigit).ToArray())!=new string(best.Tokens[i].Where(char.IsDigit).ToArray())).Any())continue;
            if(tokens.Where((t,i)=>t!=best.Tokens[i]&&(t.StartsWith(best.Tokens[i],StringComparison.Ordinal)||best.Tokens[i].StartsWith(t,StringComparison.Ordinal)||t.EndsWith(best.Tokens[i],StringComparison.Ordinal))).Any())continue;
            if(!HasAnchor(read,best.Item,index)||FullTooltipRecognition.HasConflict(best.Item,reads,items)
                ||reads.Any(r=>index.FullNames.TryGetValue(ItemRecognition.Normalize(r.Line.Text),out var other)&&other.Id!=best.Item.Id&&HasAnchor(r,other,index)))continue;
            hits.Add((best.Item,read));
        }
        if(hits.Select(h=>h.Item.Id).Distinct().Take(2).Count()>1)
            return new(null,"Native tooltip interpretations disagree about the item variant",Rectangle.Empty);
        var confirmed=hits.Where(a=>hits.Any(b=>a.Item.Id==b.Item.Id&&a.Read.Line.InputIdentity!=b.Read.Line.InputIdentity&&a.Read.Line.Bounds.IntersectsWith(b.Read.Line.Bounds)))
            .GroupBy(h=>h.Item.Id).ToArray();
        return confirmed.Length==1?new(confirmed[0].First().Item,"Two complete native tooltip titles with bounded letter recovery and confident identity words",confirmed[0].First().Read.Line.Bounds)
            :new(null,"Full tooltip spelling or variant remains unconfirmed",Rectangle.Empty);
    }
    private static bool HasAnchor(TooltipNativeRead read,ItemQuote item,ItemNameIndex index)
    {
        var strong=read.Words.Where(w=>w.Confidence>=.85&&w.InputIdentity==read.Line.InputIdentity&&read.Line.Bounds.IntersectsWith(w.Bounds))
            .Select(w=>ItemRecognition.Normalize(w.Text)).ToHashSet(StringComparer.Ordinal);
        var tokens=ItemNameIndex.Tokens(item.Name);var anchors=strong.Where(tokens.Contains).ToHashSet(StringComparer.Ordinal);
        string shortName=ItemRecognition.Normalize(item.ShortName);
        return anchors.Contains(shortName)&&index.Names.TryGetValue(shortName,out var name)&&name.Item.Id==item.Id
            ||anchors.Any(t=>t.Length>=5&&index.WordSets.Count(c=>c.Words.Contains(t))==1)
            ||anchors.Count>=2&&index.WordSets.Count(c=>anchors.IsSubsetOf(c.Words))==1;
    }
    private static int LetterDistance(string a,string b)
    {
        int[] prior=Enumerable.Range(0,b.Length+1).ToArray(),next=new int[b.Length+1];
        for(int i=1;i<=a.Length;i++)
        {
            next[0]=i;int minimum=i;
            for(int j=1;j<=b.Length;j++){next[j]=Math.Min(Math.Min(prior[j]+1,next[j-1]+1),prior[j-1]+(a[i-1]==b[j-1]?0:1));minimum=Math.Min(minimum,next[j]);}
            if(minimum>2)return 3;(prior,next)=(next,prior);
        }
        return prior[b.Length];
    }
}
