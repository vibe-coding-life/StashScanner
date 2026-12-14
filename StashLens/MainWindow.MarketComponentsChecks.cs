using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckMarketComponentsAsync(string directory,Action<bool,string> require)
    {
        var items=_activeVisualItems.Where(i=>!i.IsPack).ToArray();
        string[] names={"7.62x51mm Ultra Nosler","7.62x51mm TCW SP","7.62x51mm BCP FMJ","6.8x51mm SIG FMJ",
            ".308 ME LOKT",".308 ME","9x19mm Green Tracer","9x18mm PM SP8 gzh","9x18mm PM SP7 gzh",
            "9x18mm PM PSO gzh","9x18mm PM PSV","9x18mm PM RG028 gzh","9x18mm PM RG128 gzh",
            "5.7x28mm SS198LF","5.7x28mm R37.X","5.7x28mm L191"};
        int height=names.Length*75+100;
        var visual=new DrawingVisual();
        using(var drawing=visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,30,29)),null,new Rect(0,0,1500,height));
            for(int n=0;n<names.Length;n++)
            {
                int y=45+n*75;
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(35,41,39)),new Pen(Brushes.Black,1),new Rect(160,y-12,1300,75));
                void Text(string text,int x,int yy,bool bold=false)=>drawing.DrawText(new FormattedText(text,CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface(new FontFamily("Consolas"),FontStyles.Normal,bold?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal),
                    17,new SolidColorBrush(Color.FromRgb(223,226,216)),1),new Point(x,yy));
                Text(names[n],310,y,true);Text("Total 230000 (limit 360)",310,y+21);Text("66 RUB",1000,y+15);Text("PURCHASE",1250,y+15);
            }
        }
        var bitmap=new RenderTargetBitmap(1500,height,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
        string path=Path.Combine(directory,"market-components-synthetic-input.png");
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));using(var output=File.Create(path)) encoder.Save(output);
        using var capture=Capture.FromFile(path);var pixels=BitmapPixels.Read(capture.Image);
        var page=await Task.Run(()=>new MarketScanner().Read(pixels,CancellationToken.None));
        var seeds=page.Select(w=>MarketRecognition.Normalize(w.Text) is "PURCHASE" or "LOCKED"?w:
            w with {Confidence=MarketRecognition.LooksLikeCalibre(w.Text)? .40:w.Confidence,Text=w.Text=="RG028"?"RG@28":MarketRecognition.Normalize(w.Text)=="57X28"?"S.7x28mm":w.Text}).ToArray();
        var combined=(await Task.Run(()=>new MarketScanner().RecoverTitles(pixels,items,seeds,.68,CancellationToken.None))).ToArray();
        var offers=MarketRecognition.Recognize(combined,items,new(1500,height),.68,image:pixels);
        File.WriteAllText(Path.Combine(directory,"market-components-native-words.json"),JsonSerializer.Serialize(combined,new JsonSerializerOptions {WriteIndented=true}));
        var scan=new MarketScan(offers,"Generated Consolas font/adaptive dual-model native OCR; not original screenshot accuracy",combined);
        File.WriteAllText(Path.Combine(directory,"market-components-result.json"),JsonSerializer.Serialize(scan,new JsonSerializerOptions {WriteIndented=true}));
        require(names.Take(12).All(name=>offers.Any(o=>o.Item?.FullName==name)),"Actual adaptive OCR reads all twelve reported name/calibre examples with rejected page calibre confidence");
        require(combined.Any(w=>w.Scope=="components-best" && w.Parts?.Any(p=>p.Role.EndsWith("-digits") && p.Text=="028" && p.Confidence>=.80)==true),
            "Shipped official market fallback reads actual numeric pixels without replacing the inventory model");
        require(names.Skip(13).All(name=>offers.Any(o=>o.Item?.FullName==name)),
            "Native 5.7 calibre rereading recovers three titles after deliberately damaged prefix discovery");
        require(offers.Any(o=>o.Item is null && o.VisibleName.Contains("RG128")),"Numeric format OCR preserves unknown RG128 instead of forcing catalogue RG028");
        require(offers.Count(o=>o.Item?.Calibre=="7.84x49")==2 && offers.Single(o=>o.Item?.FullName==".308 ME").Best,
            "Native dot308 ME and LOKT remain distinct and rank correctly");
        require(offers.Any(o=>o.Item?.Code=="SP7") && offers.Any(o=>o.Item?.Code=="SP8"),"Native numeric format OCR distinguishes SP7 from SP8");
        var preview=new ScreenshotPreviewWindow(capture,new ScanSummary(MarketHits(scan),offers.Count,0),
            "SYNTHETIC COMPONENT OCR: full names/calibres and numeric formats; RG128 must remain unknown. Not real game accuracy.") {Owner=this};
        try {preview.Show();RenderWindow(preview,directory,"market-components-overlays.png",1500,height+100);}
        finally {preview.Close();}
    }
}
