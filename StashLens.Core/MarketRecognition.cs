using System.Drawing;
using System.Text.RegularExpressions;
using StashLens.Models;

namespace StashLens.Recognition;

public enum ScanTarget { Inventory, Market }
public enum MarketAvailability { Unconfirmed, PurchaseVisible, Locked }
public enum MarketBand { Check, Low, Middle, High }
public sealed record MarketPiece(string Role,string Text,double Confidence,string InputIdentity,Rectangle Bounds);
public sealed record MarketWord(Rectangle Bounds,string Text,double Confidence,string InputIdentity,string Scope="page",IReadOnlyList<MarketPiece>? Parts=null);
public sealed record MarketObservation(string Text,double Confidence,string InputIdentity,string Scope,string? ItemId,IReadOnlyList<MarketPiece>? Parts=null);
public sealed record MarketOffer(Rectangle Bounds,string VisibleName,VerifiedAmmoItem? Item,
    MarketAvailability Availability,MarketBand Band,bool Best,string Reason,IReadOnlyList<MarketObservation>? Observations=null,Rectangle? TitleBounds=null)
{
    public string Caption => Item is null ? "CHECK IDENTITY" :
        $"Pen {Item.Penetration} · "+(Availability==MarketAvailability.Locked?"LOCKED":
        Availability!=MarketAvailability.PurchaseVisible?"CHECK AVAILABILITY":Band==MarketBand.Check?"CHECK IDENTITY":
        Best?"BEST VISIBLE":Band==MarketBand.High?"HIGHER PEN":Band==MarketBand.Middle?"MID PEN":"LOWER PEN");
}
public sealed record MarketScan(IReadOnlyList<MarketOffer> Offers,string DataDescription,IReadOnlyList<MarketWord>? RawWords=null);

/// <summary>Full visible names, including calibre, are a separate evidence path from inventory abbreviations.</summary>
public static class MarketRecognition
{
    public static string Normalize(string text)=>Regex.Replace(
        Regex.Replace(text.ToUpperInvariant().Replace('×','X'),@"(?<=\d)\s*MM(?=\b|R\b)",""),"[^A-Z0-9]","");

    private sealed record Title(Rectangle Bounds,string Text,VerifiedAmmoItem? Item,string Input,
        bool Confident,double Confidence,string Scope,IReadOnlyList<MarketPiece>? Parts);

    // .300 is an explicit Tarkov display-calibre shorthand, not a guessed round name.
    // Derive every subtype from its complete canonical name; aliases still collide/abstain by exact item ID.
    private static IEnumerable<string> Names(VerifiedAmmoItem item)
    {
        yield return Normalize(item.FullName);
        if(item.Calibre==".300 Blackout" && item.FullName.StartsWith(".300 Blackout ",StringComparison.OrdinalIgnoreCase))
            yield return Normalize(".300 "+item.FullName[".300 Blackout ".Length..]);
    }

    public static bool LooksLikeCalibre(string text)=>Regex.IsMatch(text,
        @"^\s*(?:[0-9OoQqDdIiLlSsBbZz][0-9OoQqDdIiLlSsBbZz.,]*\s*[xX×/]|\.\s*[0-9OoQqDdIiLlSsBbZz]{2,3}(?=\s|[A-Za-z]|$))");

    private static List<List<Title>> Titles(IEnumerable<MarketWord> words,IReadOnlyList<VerifiedAmmoItem> items,Size size,double minimumConfidence)
    {
        var names=items.SelectMany(i=>Names(i).Select(n=>(Name:n,Item:i))).GroupBy(x=>x.Name)
            .ToDictionary(g=>g.Key,g=>g.Select(x=>x.Item).DistinctBy(i=>i.ItemId).ToArray());
        var prefixes=items.Select(i=>Normalize(i.FullName.Split(' ')[0])).ToHashSet(StringComparer.Ordinal);
        bool KnownPrefix(string text)=>prefixes.Contains(Normalize(text.Split(' ')[0]));
        var bodies=items.Select(i=>Normalize(string.Join(" ",i.FullName.Split(' ').Skip(1)))).Where(s=>s.Length>0).ToHashSet(StringComparer.Ordinal);
        bool KnownBody(string text)=>bodies.Contains(Normalize(string.Join(" ",text.Split(' ').Skip(1))));
        var clusters=new List<List<Title>>();
        foreach(var segment in Lines(words,size))
        {
            // A tall thumbnail can be grouped with the title. Only trim a leading
            // non-title fragment; never drop a suffix or complete a round code.
            int start=-1;
            for(int i=0;i<segment.Length && start<0;i++)
                for(int count=1;count<=3 && i+count<=segment.Length;count++)
                    if(prefixes.Contains(Normalize(string.Join(" ",segment.Skip(i).Take(count).Select(w=>w.Text))))) {start=i;break;}
            if(start<0)
                for(int i=0;i<segment.Length;i++)
                    if(LooksLikeCalibre(segment[i].Text) && KnownBody(string.Join(" ",segment.Skip(i).Select(w=>w.Text)))) {start=i;break;}
            if(start<0) start=Array.FindIndex(segment,w=>LooksLikeCalibre(w.Text));
            var line=start>0 && !names.ContainsKey(Normalize(string.Join(" ",segment.Select(w=>w.Text))))?segment[start..]:segment;
            string text=string.Join(" ",line.Select(w=>w.Text));string key=Normalize(text);
            names.TryGetValue(key,out var matches);
            if(matches is {Length:>0} && matches.All(i=>!Ballistic(i))) continue;
            if(matches is null && Regex.IsMatch(text,@"^\s*(?:26\s*[xX×]\s*75|40\s*[xX×]\s*46|40\s*mm|20\s*[xX×]\s*1)(?:\s*mm)?\b",RegexOptions.IgnoreCase)) continue;
            if(matches is null && !LooksLikeCalibre(text)) continue;
            var item=matches is {Length:1} && Ballistic(matches[0])?matches[0]:null;
            double confidence=line.Min(w=>w.Confidence);
            var title=new Title(Union(line.Select(w=>w.Bounds)),text,item,line[0].InputIdentity,
                double.IsFinite(confidence) && confidence>=Math.Max(.80,minimumConfidence),confidence,line[0].Scope,line.Length==1?line[0].Parts:null);
            var cluster=clusters.FirstOrDefault(g=>SameTitle(g[0].Bounds,title.Bounds));
            if(cluster is null) clusters.Add([title]);else cluster.Add(title);
        }
        var columns=clusters.Where(g=>g.Any(t=>t.Item is not null || KnownPrefix(t.Text) || KnownBody(t.Text))).Select(g=>g[0].Bounds).ToArray();
        return clusters.Where(g=>g.Any(t=>t.Item is not null || KnownPrefix(t.Text) || KnownBody(t.Text))
            || columns.Any(b=>Math.Abs(b.Left-g[0].Bounds.Left)<=Math.Max(b.Height,g[0].Bounds.Height)*3))
            .OrderBy(g=>g[0].Bounds.Y).ThenBy(g=>g[0].Bounds.X).ToList();
    }

    public static IReadOnlyList<Rectangle> TitleRegions(IEnumerable<MarketWord> words,IEnumerable<VerifiedAmmoItem> registry,Size size)
    {
        // Add horizontal context to include missed suffixes, but no quantity line below.
        var allWords=words.ToArray();
        var anchors=Titles(allWords,registry.Where(i=>!i.IsPack).ToArray(),size,.80).Select(g=>Union(g.Select(t=>t.Bounds))).ToList();
        // Recover a damaged calibre token such as .3OO from the same offer column.
        var additional=Lines(allWords,size).Where(l=>Regex.IsMatch(l[0].Text,@"^[.0-9]")
            && anchors.Any(a=>Math.Abs(a.Left-l[0].Bounds.Left)<=Math.Max(a.Height,l[0].Bounds.Height)*2))
            .Select(l=>Union(l.Select(w=>w.Bounds))).ToArray();
        foreach(var b in additional) if(!anchors.Any(a=>SameTitle(a,b))) anchors.Add(b);
        if(anchors.Count>0)
        {
            // A recognised control can expose a row whose title was missed by page segmentation.
            var controls=Lines(allWords,size).Where(l=>Normalize(string.Join(" ",l.Select(w=>w.Text))) is "PURCHASE" or "LOCKED")
                .Select(l=>Union(l.Select(w=>w.Bounds))).ToArray();
            var heights=anchors.Select(a=>a.Height).Order().ToArray();double height=heights[heights.Length/2];
            var offsets=controls.Select(c=>new {Control=c,Title=anchors.Where(a=>a.Right<c.Left)
                    .OrderBy(a=>Math.Abs(a.Top+a.Height/2d-c.Top-c.Height/2d)).FirstOrDefault()})
                .Where(x=>x.Title.Width>0 && Math.Abs(x.Control.Top+x.Control.Height/2d-x.Title.Top-x.Title.Height/2d)<height*3)
                .Select(x=>x.Control.Top+x.Control.Height/2d-x.Title.Top-x.Title.Height/2d).Order().ToArray();
            if(offsets.Length>0)
            {
                double offset=offsets[offsets.Length/2];int left=anchors.Select(a=>a.Left).Order().ElementAt(anchors.Count/2);
                int right=Math.Min(size.Width,anchors.Max(a=>a.Right)+(int)(height*2));
                foreach(var control in controls)
                {
                    int top=(int)Math.Round(control.Top+control.Height/2d-offset-height/2);
                    var b=Rectangle.FromLTRB(left,Math.Max(0,top),right,Math.Min(size.Height,top+(int)height));
                    if(b.Height>0 && !anchors.Any(a=>SameTitle(a,b))) anchors.Add(b);
                }
            }
        }
        return anchors.OrderBy(b=>b.Top).Select(b=>Rectangle.FromLTRB(Math.Max(0,b.Left-4),Math.Max(0,b.Top-1),
                Math.Min(size.Width,b.Right+Math.Max(40,b.Height*4)),Math.Min(size.Height,b.Bottom+1))).Take(40).ToArray();
    }

    public static IReadOnlyList<MarketOffer> Recognize(IEnumerable<MarketWord> words,
        IEnumerable<VerifiedAmmoItem> registry,Size imageSize,double minimumConfidence=.80,
        CancellationToken cancellation=default,PixelImage? image=null)
    {
        cancellation.ThrowIfCancellationRequested();
        var allWords=words.ToArray();var items=registry.Where(i=>!i.IsPack).ToArray();
        var groups=Lines(allWords,imageSize).ToArray();var clusters=Titles(allWords,items,imageSize,minimumConfidence);
        var offers=new List<MarketOffer>();
        foreach(var cluster in clusters)
        {
            cancellation.ThrowIfCancellationRequested();
            // Crop retries carry expanded context bounds. Page title boxes anchor row geometry.
            var anchors=cluster.Where(c=>c.Scope=="page").ToArray();
            var bounds=Union((anchors.Length>0?anchors:cluster.ToArray()).Select(c=>c.Bounds));
            var known=cluster.Where(c=>c.Item is not null).Select(c=>c.Item!).DistinctBy(i=>i.ItemId).ToArray();
            var item=known.Length==1?known[0]:null;
            var exact=cluster.Where(c=>c.Item?.ItemId==item?.ItemId && c.Item is not null && c.Confident
                && !string.IsNullOrWhiteSpace(c.Input)).DistinctBy(c=>c.Input).ToArray();
            // Unknown page segmentation may be corrected by two exact close-up reads.
            // Recognised competing variants and explicit unknown suffixes still veto.
            bool suffixConflict=item is not null && cluster.Where(c=>c.Item is null).Any(c=>Names(item).Any(n=>
                Normalize(c.Text).StartsWith(n,StringComparison.Ordinal) && Normalize(c.Text).Length>n.Length));
            bool Independent(Title a,Title b)
            {
                var first=(a.Parts?.Select(p=>p.InputIdentity)??[a.Input]).ToHashSet(StringComparer.Ordinal);
                return !(b.Parts?.Select(p=>p.InputIdentity)??[b.Input]).Any(first.Contains);
            }
            bool verified=item is not null && exact.Any(a=>exact.Any(b=>a.Input!=b.Input && Independent(a,b))) && !suffixConflict;
            var column=clusters.Where(g=>Math.Abs(g[0].Bounds.Left-bounds.Left)<bounds.Height*3)
                .Select(g=>g[0].Bounds).OrderBy(b=>b.Top).ToArray();
            var columnControls=groups.Where(l=>l[0].Bounds.Left>bounds.Right+bounds.Height
                && Normalize(string.Join(" ",l.Select(w=>w.Text))) is "PURCHASE" or "LOCKED").ToArray();
            double step=MarketRowGeometry.EstimateStep(column,columnControls.Select(l=>Union(l.Select(w=>w.Bounds))),bounds.Height);
            double next=column.Where(b=>b.Top>bounds.Top+bounds.Height).Select(b=>(double)b.Top).DefaultIfEmpty(bounds.Top+step).Min();
            int top=Math.Max(0,(int)Math.Round(bounds.Top-step*.23));
            int bottom=Math.Min(imageSize.Height,(int)Math.Round(Math.Min(next,bounds.Top+step)-step*.23));
            var controls=groups.Where(l=>l[0].Bounds.Left>bounds.Right+bounds.Height
                && l.Average(w=>w.Bounds.Top+w.Bounds.Height/2d)>=top
                && l.Average(w=>w.Bounds.Top+w.Bounds.Height/2d)<bottom)
                .Select(l=>new {Text=Normalize(string.Join(" ",l.Select(w=>w.Text))),Input=l[0].InputIdentity,
                    Confident=l.All(w=>double.IsFinite(w.Confidence) && w.Confidence>=Math.Max(.80,minimumConfidence)),
                    Bounds=Union(l.Select(w=>w.Bounds))}).ToArray();
            var availability=controls.Any(s=>s.Text=="LOCKED")?MarketAvailability.Locked:
                controls.Where(s=>s.Text=="PURCHASE" && s.Confident).Select(s=>s.Input).Where(s=>!string.IsNullOrWhiteSpace(s)).Distinct().Count()>=2
                ?MarketAvailability.PurchaseVisible:MarketAvailability.Unconfirmed;
            // All rows use the same offer column; include icon, price, expiry and control.
            int right=columnControls.Length>0?(int)Math.Round(columnControls.Max(l=>l.Max(w=>w.Bounds.Right))+step*.5):imageSize.Width;
            int left=Math.Max(0,(int)Math.Round(column.Min(b=>b.Left)-step*1.1));
            right=Math.Clamp(right,bounds.Right,imageSize.Width);
            if(image is not null && image.Width==imageSize.Width && image.Height==imageSize.Height)
            {
                top=MarketRowGeometry.FindDivider(image,left,right,top,(int)(step*.14));
                bottom=MarketRowGeometry.FindDivider(image,left,right,bottom,(int)(step*.14));
            }
            var frame=Rectangle.FromLTRB(left,Math.Min(top,bounds.Top),right,Math.Max(bounds.Bottom,bottom));
            string reason=verified?"Complete calibre/name confirmed by two distinct native OCR inputs; availability is screenshot-only":
                known.Length>1?"CHECK: competing canonical full names were read in this row":suffixConflict?"CHECK: unresolved title suffix conflicts with the proposed identity":
                $"CHECK: {exact.Length} confident exact native title reads; two are required";
            offers.Add(new(frame,cluster[0].Text,verified?item:null,availability,MarketBand.Check,false,reason,
                cluster.Select(c=>new MarketObservation(c.Text,c.Confidence,c.Input,c.Scope,c.Item?.ItemId,c.Parts)).ToArray(),bounds));
        }
        return Rank(offers);
    }

    public static IReadOnlyList<MarketOffer> Rank(IEnumerable<MarketOffer> input)
    {
        var offers=input.Select(o=>o with {Band=MarketBand.Check,Best=false}).ToArray();
        foreach(var group in offers.Select((o,i)=>(Offer:o,Index:i))
            .Where(x=>x.Offer.Item is not null && Ballistic(x.Offer.Item) && x.Offer.Availability==MarketAvailability.PurchaseVisible)
            .GroupBy(x=>x.Offer.Item!.Calibre,StringComparer.Ordinal))
        {
            // Relative rank within each calibre, using distinct penetration values so duplicate offers do not skew tiers.
            var pens=group.Select(x=>x.Offer.Item!.Penetration).Distinct().Order().ToArray();
            foreach(var x in group)
            {
                int rank=Array.IndexOf(pens,x.Offer.Item!.Penetration);
                var band=rank==pens.Length-1?MarketBand.High:rank==0?MarketBand.Low:MarketBand.Middle;
                offers[x.Index]=x.Offer with {Band=band,Best=rank==pens.Length-1};
            }
        }
        return offers;
    }

    private static bool Ballistic(VerifiedAmmoItem i)=>!i.IsPack && !NonBallisticItems.IsExcluded(
        new AmmoEntry(i.Code,i.Calibre,i.Penetration,PenetrationApplicable:i.PenetrationApplicable));

    private static bool SameTitle(Rectangle a,Rectangle b)=>Math.Abs(a.Top+a.Height/2d-b.Top-b.Height/2d)<Math.Max(a.Height,b.Height)*.65
        && Math.Abs(a.Left-b.Left)<Math.Max(a.Height,b.Height)*2;

    private static Rectangle Union(IEnumerable<Rectangle> rectangles)=>rectangles.Aggregate(Rectangle.Union);

    private static IEnumerable<MarketWord[]> Lines(IEnumerable<MarketWord> words,Size size)
    {
        foreach(var input in words.Where(w=>w.Bounds.Width>0 && w.Bounds.Height>0 && w.Bounds.Left>=0 && w.Bounds.Top>=0
            && w.Bounds.Right<=size.Width && w.Bounds.Bottom<=size.Height && !string.IsNullOrWhiteSpace(w.Text)).GroupBy(w=>(w.InputIdentity,w.Scope)))
        {
            var rows=new List<List<MarketWord>>();
            foreach(var word in input.OrderBy(w=>w.Bounds.Top+w.Bounds.Height/2d))
            {
                var row=rows.FirstOrDefault(r=>Math.Abs(r.Average(w=>w.Bounds.Top+w.Bounds.Height/2d)-(word.Bounds.Top+word.Bounds.Height/2d))
                    <Math.Max(word.Bounds.Height,r.Average(w=>w.Bounds.Height))*.5);
                if(row is null) rows.Add([word]);else row.Add(word);
            }
            foreach(var row in rows)
            {
                var segment=new List<MarketWord>();
                foreach(var word in row.OrderBy(w=>w.Bounds.Left))
                {
                    if(segment.Count>0 && word.Bounds.Left-segment[^1].Bounds.Right>Math.Max(20,Math.Max(word.Bounds.Height,segment[^1].Bounds.Height)*2.5))
                    {yield return segment.ToArray();segment.Clear();}
                    segment.Add(word);
                }
                if(segment.Count>0) yield return segment.ToArray();
            }
        }
    }
}
