using System.Drawing;
using System.Security.Cryptography;
using StashLens.Recognition;
using Tesseract;

namespace StashLens.Services;
internal sealed record TraderOcrCrop(Rectangle Bounds,string PngBase64,string Sha256);
internal sealed record TraderScreenRead(IReadOnlyList<TraderCountdown> Timers,IReadOnlyList<MarketWord> Words,IReadOnlyList<TraderSyncState>? States=null,IReadOnlyList<TraderOcrCrop>? Crops=null);
internal static class TraderScreenReader
{
    internal static TraderScreenRead Read(Bitmap bitmap,DateTimeOffset capturedAt,CancellationToken token,bool diagnosticPixels=false)
    {
        var top=new Rectangle(0,0,bitmap.Width,Math.Max(1,(int)Math.Ceiling(bitmap.Height*.45)));
        using var cropped=bitmap.Clone(top,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        var words=new MarketScanner().Read(BitmapPixels.Read(cropped),token).ToList();
        var crops=new List<TraderOcrCrop>();
        var anchors=words.Where(w=>w.Confidence>=.5&&TraderWatch.Traders.Any(t=>TraderScreenSync.NormalizeName(t.Name)==TraderScreenSync.NormalizeName(w.Text)))
            .GroupBy(w=>TraderScreenSync.NormalizeName(w.Text)).Select(g=>g.OrderByDescending(w=>w.Confidence).First()).ToArray();
        using var engine=new TesseractEngine(Path.Combine(AppContext.BaseDirectory,"tessdata","market"),"eng",EngineMode.Default);
        foreach(var anchor in anchors)
        {
            token.ThrowIfCancellationRequested();int h=Math.Max(9,anchor.Bounds.Height),cx=anchor.Bounds.Left+anchor.Bounds.Width/2;
            var name=new Rectangle(anchor.Bounds.Left-4,anchor.Bounds.Top-2,anchor.Bounds.Width+8,h+4);
            var regions=TraderScreenSync.TimerRegions(anchor,words,anchors);
            Recover(name,false);
            foreach(var timer in regions)Recover(timer,true);
        }
        return new(TraderScreenSync.Recognize(words,capturedAt),words,TraderScreenSync.ReadStates(words),crops);
        void Recover(Rectangle proposed,bool clock)
        {
            var area=Rectangle.Intersect(proposed,top);if(area.Width<2||area.Height<2)return;
            using var crop=bitmap.Clone(area,System.Drawing.Imaging.PixelFormat.Format24bppRgb);var pixels=BitmapPixels.Read(crop);
            if(clock&&diagnosticPixels&&crops.All(c=>c.Bounds!=area))
            {
                using var png=new MemoryStream();crop.Save(png,System.Drawing.Imaging.ImageFormat.Png);
                if(png.Length<=128*1024){byte[] bytes=png.ToArray();crops.Add(new(area,Convert.ToBase64String(bytes),Convert.ToHexString(SHA256.HashData(bytes))));}
            }
            engine.SetVariable("tessedit_char_whitelist",clock?"0123456789:":"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz ");
            for(int pass=0;pass<(clock?12:4);pass++)
            {
                token.ThrowIfCancellationRequested();int scale=pass<2||pass is 8 or 9?3:pass is 4 or 5 or 10 or 11?6:4;var resized=pixels.Resize(pixels.Width*scale,pixels.Height*scale);
                var rgb=new byte[resized.Rgb.Length];
                for(int y=0;y<resized.Height;y++)for(int x=0;x<resized.Width;x++)
                {
                    int light=resized.Luma(x,y);byte value=(byte)(pass%2==0?255-light:light>=130?0:255);
                    int p=(y*resized.Width+x)*3;rgb[p]=rgb[p+1]=rgb[p+2]=value;
                }
                int padding=clock?16:0;int width=resized.Width+padding*2,height=resized.Height+padding*2;
                var padded=Enumerable.Repeat((byte)255,width*height*3).ToArray();
                for(int y=0;y<resized.Height;y++)Array.Copy(rgb,y*resized.Width*3,padded,((y+padding)*width+padding)*3,resized.Width*3);
                byte[] pgm=new PixelImage(width,height,padded).Pgm();var mode=clock&&(pass is 2 or 3||pass>=8)?PageSegMode.SingleWord:clock&&pass>=6?PageSegMode.RawLine:PageSegMode.SingleLine;
                if(clock)pgm=ClockTextPixels.Prepare(pixels,scale,pass%2==1).Pgm();
                string input=Convert.ToHexString(SHA256.HashData(pgm))+":"+(int)mode;
                using var pix=Pix.LoadFromMemory(pgm);using var page=engine.Process(pix,mode);
                var digitConfidence=new List<double>();string glyphText="";
                if(clock)
                {
                    using var symbols=page.GetIterator();symbols.Begin();
                    do
                    {
                        string symbol=(symbols.GetText(PageIteratorLevel.Symbol)??"").Trim();glyphText+=symbol;
                        if(symbol.Length==1&&char.IsDigit(symbol[0]))digitConfidence.Add(symbols.GetConfidence(PageIteratorLevel.Symbol)/100d);
                    }while(symbols.Next(PageIteratorLevel.Symbol));
                }
                using var iterator=page.GetIterator();iterator.Begin();
                do
                {
                    string? text=iterator.GetText(PageIteratorLevel.TextLine);
                    if(!string.IsNullOrWhiteSpace(text)&&iterator.TryGetBoundingBox(PageIteratorLevel.TextLine,out var box))
                    {
                        var bounds=Rectangle.FromLTRB(area.Left+(box.X1-padding)/scale,area.Top+(box.Y1-padding)/scale,area.Left+(box.X2-padding+scale-1)/scale,area.Top+(box.Y2-padding+scale-1)/scale);
                        words.Add(new(bounds,text.Trim(),iterator.GetConfidence(PageIteratorLevel.TextLine)/100d,input,clock?"trader-clock":"trader-sync"));
                        // Word confidence penalises hh:mm:ss as an English word. Native
                        // symbol certainty measures the six actual digits instead. Keep
                        // the raw line too, and the SAME pixel/layout input identity.
                        if(clock&&digitConfidence.Count==6&&new string(glyphText.Where(char.IsDigit).ToArray())==new string(text.Where(char.IsDigit).ToArray()))
                            words.Add(new(bounds,text.Trim(),Math.Min(digitConfidence.Average(),digitConfidence.Min()+.20),input,"trader-clock-glyphs"));
                    }
                }while(iterator.Next(PageIteratorLevel.TextLine));
            }
        }
    }
}
