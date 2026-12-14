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
    private async Task CheckMarketRecoveryAsync(string directory,Action<bool,string> require)
    {
        var items=_activeVisualItems.Where(i=>!i.IsPack).ToArray();
        var names=new[]{"7.62x51mm Ultra Nosler","7.62x51mm TCW SP","7.62x51mm BCP FMJ","6.8x51mm SIG FMJ",
            "7.62x51mm M80","6.8x51mm SIG Hybrid",".300 Whisper",".300 Blackout V-Max","5.56x45mm MK 255 Mod 0 (RRLP)"};
        var visual=new DrawingVisual();
        using(var drawing=visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,30,29)),null,new Rect(0,0,1400,850));
            for(int n=0;n<names.Length;n++)
            {
                int y=50+n*85;
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(35,41,39)),new Pen(Brushes.Black,1),new Rect(0,y-12,1400,85));
                void Text(string value,int x,int yy,bool bold=false)=>drawing.DrawText(new FormattedText(value,CultureInfo.InvariantCulture,
                    FlowDirection.LeftToRight,new Typeface(new FontFamily("Arial"),FontStyles.Normal,bold?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal),
                    17,new SolidColorBrush(Color.FromRgb(223,226,216)),1),new Point(x,yy));
                Text(names[n],310,y,true);Text("Total 230000 (limit 360)",310,y+22);Text("66 RUB",900,y+16);
                Text(n is 4 or 5?"LOCKED":"PURCHASE",1150,y+16);
            }
        }
        var bitmap=new RenderTargetBitmap(1400,850,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
        string path=Path.Combine(directory,"market-recovery-synthetic-input.png");
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var output=File.Create(path)) encoder.Save(output);
        using var capture=Capture.FromFile(path);var pixels=BitmapPixels.Read(capture.Image);
        // In-memory OCR ablation: native recovery still reads the real generated pixels.
        // Unknown page text/low confidence are supplied explicitly, never counted as native confirmation.
        var pageWords=await Task.Run(()=>new MarketScanner().Read(pixels,CancellationToken.None));
        var controls=pageWords.Where(w=>MarketRecognition.Normalize(w.Text) is "PURCHASE" or "LOCKED");
        var seeds=names.Select((name,n)=>(Name:name,Index:n)).Where(x=>x.Index!=6).Select(x=>new MarketWord(new(310,50+x.Index*85,Math.Min(500,x.Name.Length*9),18),
            x.Index==8?x.Name.Replace("Mod 0","Mod @"):x.Name,.40,"synthetic low-confidence page seed","page")).Concat(controls).ToArray();
        var recovered=await Task.Run(()=>new MarketScanner().RecoverTitles(pixels,items,seeds,.68,CancellationToken.None));
        File.WriteAllText(Path.Combine(directory,"market-recovery-native-words.json"),JsonSerializer.Serialize(recovered,new JsonSerializerOptions {WriteIndented=true}));
        var offers=MarketRecognition.Recognize(recovered,items,new(1400,850),.68,image:pixels);
        var scan=new MarketScan(offers,"Synthetic crop-recovery/native OCR test; not real game accuracy",recovered);
        File.WriteAllText(Path.Combine(directory,"market-recovery-synthetic-result.json"),JsonSerializer.Serialize(scan,new JsonSerializerOptions {WriteIndented=true}));
        require(offers.Count==names.Length && offers.All(o=>o.Item is not null),"Actual native close-up OCR recovers nine mixed-calibre titles from rejected page observations");
        require(offers.Single(o=>o.Item?.Code=="RRLP").Item is not null,"Actual native crop OCR recovers Mod 0 after the uploaded Mod @ failure pattern");
        require(offers.Count(o=>o.Item?.Calibre==".300 Blackout")==2 && offers.Single(o=>o.Item?.Code=="V-Max").Best,
            "Actual crop OCR recognises .300 Whisper and V-Max without per-round training");
        require(offers.Single(o=>o.Item?.Code=="BCP FMJ").Best && offers.Count(o=>o.Availability==MarketAvailability.Locked)==2,
            "Mixed native recovery ranks available 7.62 offers independently and excludes locked M80/Hybrid");
        require(offers.All(o=>o.Bounds.Left<310 && o.Bounds.Right>=1250 && o.Bounds.Width>900),"Full offer frames include the price, expiry and purchase columns");
        var preview=new ScreenshotPreviewWindow(capture,new ScanSummary(MarketHits(scan),offers.Count,0),
            "SYNTHETIC NATIVE CROP TEST: whole-row outlines; .300 and mixed calibres; not original screenshot accuracy.") {Owner=this};
        try {preview.Show();RenderWindow(preview,directory,"market-recovery-synthetic-overlays.png",1400,940);}
        finally {preview.Close();}
        var control=new Window {Width=180,Height=100,Topmost=true,ShowActivated=false,Content="Capture exclusion check"};
        try
        {
            Show();control.Show();
            bool observed=false;
            using(var hidden=await CaptureMarketMonitorAsync(()=>
            {
                observed=!IsVisible && !control.IsVisible;
                return new ScreenCapture(new System.Drawing.Bitmap(20,20),new(0,0,20,20),"[TEST]");
            },CancellationToken.None)) {}
            require(observed,"Market capture callback runs with main and auxiliary app windows actually hidden");
            require(IsVisible && control.IsVisible,"Market capture restores application windows afterwards");
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();bool called=false,thrown=false;
            try {using var unused=await CaptureMarketMonitorAsync(()=>{called=true;throw new InvalidOperationException();},cancelled.Token);}
            catch(OperationCanceledException){thrown=true;}
            require(thrown && !called && IsVisible && control.IsVisible,"Cancelled market capture restores windows and skips capture");
        }
        finally {control.Close();}
    }
}
