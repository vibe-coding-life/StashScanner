using System.Security.Cryptography;
using StashLens.Recognition;
using Tesseract;

namespace StashLens.Services;

/// <summary>Screenshot-only native text recognition; no game, input or market API access.</summary>
public sealed partial class MarketScanner
{
    public MarketScan Scan(System.Drawing.Bitmap image,IReadOnlyList<VerifiedAmmoItem> items,
        string dataDescription,double minimumConfidence,CancellationToken cancellation,IProgress<ScanProgress>? progress=null)
    {
        var pixels=BitmapPixels.Read(image);
        var words=Read(pixels,cancellation,progress,items,minimumConfidence);
        return new(MarketRecognition.Recognize(words,items,new(image.Width,image.Height),minimumConfidence,cancellation,pixels),dataDescription,words);
    }

    public IReadOnlyList<MarketWord> Read(PixelImage image,CancellationToken cancellation,IProgress<ScanProgress>? progress=null,
        IReadOnlyList<VerifiedAmmoItem>? registry=null,double minimumConfidence=.80)
    {
        cancellation.ThrowIfCancellationRequested();
        TesseractEnviornment.CustomSearchPath=AppContext.BaseDirectory;
        using var engine=new TesseractEngine(Path.Combine(AppContext.BaseDirectory,"tessdata"),"eng",EngineMode.Default);
        var result=new List<MarketWord>();
        int scale=(long)image.Width*image.Height<=4500000?2:1;
        progress?.Report(new(0,registry is null?2:0));
        for(int pass=0;pass<2;pass++)
        {
            cancellation.ThrowIfCancellationRequested();
            var prepared=Prepare(image,scale,pass==1,cancellation);
            byte[] pgm=prepared.Pgm();
            string identity=Convert.ToHexString(SHA256.HashData(pgm))+":11";
            using var pix=Pix.LoadFromMemory(pgm);
            using var page=engine.Process(pix,PageSegMode.SparseText);
            using var iterator=page.GetIterator();
            iterator.Begin();
            do
            {
                cancellation.ThrowIfCancellationRequested();
                string? text=iterator.GetText(PageIteratorLevel.Word);
                if(string.IsNullOrWhiteSpace(text) || !iterator.TryGetBoundingBox(PageIteratorLevel.Word,out var rect)) continue;
                result.Add(new(System.Drawing.Rectangle.FromLTRB(rect.X1/scale,rect.Y1/scale,
                    (rect.X2+scale-1)/scale,(rect.Y2+scale-1)/scale),text.Trim(),iterator.GetConfidence(PageIteratorLevel.Word)/100d,identity));
            }while(iterator.Next(PageIteratorLevel.Word));
            progress?.Report(new(pass+1,registry is null?2:0));
        }
        return registry is null?result:RecoverTitles(engine,image,registry,result,minimumConfidence,cancellation,progress);
    }

    internal IReadOnlyList<MarketWord> RecoverTitles(PixelImage image,IReadOnlyList<VerifiedAmmoItem> registry,
        IReadOnlyList<MarketWord> pageWords,double minimumConfidence,CancellationToken cancellation)
    {
        TesseractEnviornment.CustomSearchPath=AppContext.BaseDirectory;
        using var engine=new TesseractEngine(Path.Combine(AppContext.BaseDirectory,"tessdata"),"eng",EngineMode.Default);
        return RecoverTitles(engine,image,registry,pageWords,minimumConfidence,cancellation,null);
    }

    private static IReadOnlyList<MarketWord> RecoverTitles(TesseractEngine engine,PixelImage image,
        IReadOnlyList<VerifiedAmmoItem> registry,IReadOnlyList<MarketWord> pageWords,double minimumConfidence,
        CancellationToken cancellation,IProgress<ScanProgress>? progress)
    {
        var result=pageWords.ToList();
        var size=new System.Drawing.Size(image.Width,image.Height);
        var coarse=MarketRecognition.Recognize(result,registry,size,minimumConfidence,cancellation);
        var regions=MarketRecognition.TitleRegions(result,registry,size).Where(region=>!coarse.Any(o=>o.Item is not null
            && o.TitleBounds is { } b && region.Contains(b.Left+b.Width/2,b.Top+b.Height/2))).ToArray();
        int total=2+regions.Length*20,completed=2;
        progress?.Report(new(completed,total));
        TesseractEngine? fallback=null;
        bool Resolved(System.Drawing.Rectangle region)=>MarketRecognition.Recognize(result,registry,size,minimumConfidence,cancellation)
            .Any(o=>o.Item is not null && o.TitleBounds is { } b && region.Contains(b.Left+b.Width/2,b.Top+b.Height/2));
        void Titles(TesseractEngine reader,PixelImage crop,System.Drawing.Rectangle region,string scope)
        {
            for(int pass=0;pass<6;pass++)
            {
                var reading=ReadTitle(reader,crop,region,pass,scope,cancellation);
                if(reading is not null) result.Add(reading);
                progress?.Report(new(++completed,total));
            }
        }
        void Skip(int count) {total-=count;progress?.Report(new(completed,total));}
        try
        {
            foreach(var region in regions)
            {
                var parts=MarketTitleParts.Locate(region,pageWords,size,registry);
                var crop=image.Crop(parts?.Band??region);
                Titles(engine,crop,region,"title");
                if(Resolved(region)) {Skip(14);continue;}
                if(parts is not null)
                {
                    for(int pass=0;pass<4;pass++)
                    {
                        var reading=ReadComponents(engine,image,parts,pageWords,registry,pass,cancellation);
                        if(reading is not null) result.Add(reading);
                        progress?.Report(new(++completed,total));
                    }
                }
                else Skip(4);
                if(Resolved(region)) {Skip(10);continue;}
                // The official alternate model reads pixels, never an expected round name.
                // Identical pixel/layout inputs across models cannot corroborate themselves.
                cancellation.ThrowIfCancellationRequested();
                fallback??=new TesseractEngine(Path.Combine(AppContext.BaseDirectory,"tessdata","market"),"eng",EngineMode.Default);
                Titles(fallback,crop,region,"title-best");
                if(Resolved(region) || parts is null) {Skip(4);continue;}
                for(int pass=0;pass<4;pass++)
                {
                    var reading=ReadComponents(fallback,image,parts,pageWords,registry,pass,cancellation,"components-best");
                    if(reading is not null) result.Add(reading);
                    progress?.Report(new(++completed,total));
                }
            }
        }
        finally {fallback?.Dispose();}
        return result;
    }

    private static MarketWord? ReadTitle(TesseractEngine engine,PixelImage crop,System.Drawing.Rectangle region,
        int pass,string scope,CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        engine.SetVariable("tessedit_char_whitelist",FullAlphabet);
        int scale=pass switch {2 or 3=>3,5=>5,_=>4};
        int cutoff=pass==4?110:140;
        // Keep antialiased strokes and complementary binary inputs; no catalogue hints.
        var prepared=Prepare(crop,scale,pass is 1 or 3 or 4 or 5,cancellation,cutoff);
        byte[] pgm=Pad(prepared,12).Pgm();
        string identity=Convert.ToHexString(SHA256.HashData(pgm))+":7";
        using var pix=Pix.LoadFromMemory(pgm);using var page=engine.Process(pix,PageSegMode.SingleLine);
        string text=page.GetText().Trim();
        using var iterator=page.GetIterator();iterator.Begin();var confidences=new List<double>();
        do
        {
            if(!string.IsNullOrWhiteSpace(iterator.GetText(PageIteratorLevel.Word)))
                confidences.Add(iterator.GetConfidence(PageIteratorLevel.Word)/100d);
        }while(iterator.Next(PageIteratorLevel.Word));
        return text.Length>0?new(region,text,confidences.DefaultIfEmpty(0).Min(),identity,scope):null;
    }

    private static PixelImage Pad(PixelImage image,int padding)
    {
        int width=image.Width+2*padding,height=image.Height+2*padding;
        var rgb=Enumerable.Repeat((byte)255,checked(width*height*3)).ToArray();
        for(int y=0;y<image.Height;y++) Array.Copy(image.Rgb,y*image.Width*3,rgb,((y+padding)*width+padding)*3,image.Width*3);
        return new(width,height,rgb);
    }

    private static PixelImage Prepare(PixelImage image,int scale,bool binary,CancellationToken cancellation,int cutoff=140)
    {
        var resized=scale==1?image:image.Resize(image.Width*scale,image.Height*scale);
        var rgb=new byte[resized.Rgb.Length];
        for(int y=0;y<resized.Height;y++)
        {
            cancellation.ThrowIfCancellationRequested();
            for(int x=0;x<resized.Width;x++)
            {
                int light=resized.Luma(x,y);
                byte value=(byte)(binary?(light>=cutoff?0:255):255-light);
                int p=(y*resized.Width+x)*3;rgb[p]=rgb[p+1]=rgb[p+2]=value;
            }
        }
        return new(resized.Width,resized.Height,rgb);
    }
}
