using System.Security.Cryptography;
using System.Drawing;
using StashLens.Recognition;
using Tesseract;

namespace StashLens.Services;

public sealed partial class MarketScanner
{
    // The caption crop is anchored to the selected inventory tile.
    internal static (ItemMatch Match,IReadOnlyList<MarketWord> Words) ReadLocatedItemTitle(Bitmap bitmap,Rectangle bounds,float scale,IReadOnlyList<ItemQuote> items,CancellationToken token,ItemTextSession? session=null)
    {
        token.ThrowIfCancellationRequested();
        if (BitmapPixels.FindTraderPriceOrigin(bitmap, bounds.Location, scale) is not null)
            return (new(null, "Trader price occupies the item caption", bounds), []);

        var tight=new Rectangle(bounds.Left+(int)Math.Round(3*scale),bounds.Top+(int)Math.Round(scale),Math.Max(1,bounds.Width-(int)Math.Round(4*scale)),(int)Math.Round(14*scale));
        var padded=new Rectangle(bounds.Left-(int)Math.Round(2*scale),bounds.Top-(int)Math.Round(scale),bounds.Width+(int)Math.Round(4*scale),(int)Math.Round(20*scale));
        var edgeBand = new Rectangle(bounds.Left, bounds.Top, bounds.Width, (int)Math.Round(14 * scale));
        return ReadItemTextRegions(bitmap, [tight, padded], items, false, token, session, edgeBand);
    }
    internal static (ItemMatch Match,IReadOnlyList<MarketWord> Words) ReadItemTextRegions(Bitmap bitmap,IEnumerable<Rectangle> regions,IReadOnlyList<ItemQuote> items,bool full,CancellationToken token,ItemTextSession? session=null,Rectangle? captionEdgeBand=null)
    {
        using var owned=session is null?new ItemTextSession():null;session??=owned!;
        lock(session)
        {
        token.ThrowIfCancellationRequested();
        var nameIndex=session.Index(items);
        var crops=new List<(Rectangle Bounds,PixelImage Pixels)>();
        foreach (var area in regions) AddCrop(area);
        int regularCrops = crops.Count;
        if (captionEdgeBand is { } edgeBand) AddCrop(edgeBand);

        void AddCrop(Rectangle area)
        {
            var region = Rectangle.Intersect(area, new Rectangle(0, 0, bitmap.Width, bitmap.Height));
            if (region.IsEmpty) return;
            using var crop = bitmap.Clone(region, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            crops.Add((region, BitmapPixels.Read(crop)));
        }

        string cacheKey = ItemTextSession.Key(crops, full) + ":" + regularCrops;
        if(session.TryGet(cacheKey,out var cached))return cached;
        (ItemMatch Match,IReadOnlyList<MarketWord> Words) Finish(ItemMatch match,List<MarketWord> readings)
        {var result=(match,(IReadOnlyList<MarketWord>)readings.ToArray());session.Store(cacheKey,result);return result;}
        var words=new List<MarketWord>();var records=new List<TooltipNativeRead>();
        var models=new List<string>{Path.Combine(AppContext.BaseDirectory,"tessdata")};
        string accurate=Path.Combine(AppContext.BaseDirectory,"tessdata","market");
        if(full&&File.Exists(Path.Combine(accurate,"eng.traineddata")))models.Add(accurate);
        foreach(string data in models)
        {
        var engine=session.Engine(data);
        var modelWords=new List<MarketWord>();
        for (int cropIndex = 0; cropIndex < crops.Count; cropIndex++)
        {
            var (region, crop) = crops[cropIndex];
            bool edge = cropIndex >= regularCrops;
            for (int pass = 0; pass < (edge ? 2 : 8); pass++)
            {
                token.ThrowIfCancellationRequested();bool contrast=full&&pass<2;int originalPass=full?pass-2:pass;
                // The whole top edge retains captions clipped by the game.
                // Two binary scales give distinct native inputs for those glyphs.
                int scale = edge ? 4 + pass : contrast ? pass + 4 : originalPass < 2 ? 3 : originalPass < 4 ? 4 : originalPass < 6 ? 5 : 6;
                bool binary = edge || !contrast && originalPass % 2 == 1;
                int cutoff = edge ? 105 : full ? 120 : 110;
                var prepared = Pad(Prepare(contrast ? TooltipTextPixels.Stretch(crop) : crop, scale, binary, token, cutoff), 10);
                byte[] pgm = prepared.Pgm();
                var mode = full && (contrast || originalPass < 2) ? PageSegMode.SingleBlock
                    : edge || originalPass < 4 ? PageSegMode.SingleLine : originalPass < 6 ? PageSegMode.RawLine : PageSegMode.SingleWord;
                string identity=Convert.ToHexString(SHA256.HashData(pgm))+":"+(int)mode;
                using var pix=Pix.LoadFromMemory(pgm);using var page=engine.Process(pix,mode);
                using var iterator=page.GetIterator();iterator.Begin();var confidence=new List<double>();var components=new List<MarketWord>();
                do
                {
                    string native=iterator.GetText(PageIteratorLevel.Word)??"";
                    if(ItemRecognition.Normalize(native).Length==0)continue;
                    double score=iterator.GetConfidence(PageIteratorLevel.Word)/100d;confidence.Add(score);
                    if(full&&iterator.TryGetBoundingBox(PageIteratorLevel.Word,out var box))
                        components.Add(new(Rectangle.FromLTRB(region.Left+(box.X1-10)/scale,region.Top+(box.Y1-10)/scale,region.Left+(box.X2-10+scale-1)/scale,region.Top+(box.Y2-10+scale-1)/scale),native.Trim(),score,identity,"item-tooltip-word"));
                }while(iterator.Next(PageIteratorLevel.Word));
                string text=page.GetText().Trim();if(text.Length==0)continue;
                var line=new MarketWord(region,text,confidence.DefaultIfEmpty(0).Min(),identity,full?"item-tooltip":"item-title");
                words.Add(line);modelWords.Add(line);
                var found=ItemRecognition.Match(modelWords,items,new(region.Left+region.Width/2,region.Top+region.Height/2),full,nameIndex);
                if(full)
                {
                    words.AddRange(components);records.Add(new(line,components));
                    if(found.Item is null)found=FullTooltipRecognition.Match(records,items,nameIndex);
                    if(found.Item is null)found=TooltipNameRecovery.Match(records,items,nameIndex);
                }
                if(found.Item is not null&&(!full||!FullTooltipRecognition.HasConflict(found.Item,records,items)))return Finish(found,words);
            }
        }
        }
        return Finish(new(null,"No complete native item title confirmed",Rectangle.Empty),words);
        }
    }
}
