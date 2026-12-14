using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckMarketAsync(string directory,Action<bool,string> require)
    {
        ScanTargetBox.SelectedIndex=1;UpdateLayout();
        require(_settings.ScanTarget==ScanTarget.Market && Models.AppSettings.Load().ScanTarget==ScanTarget.Market,"Market mode selection persists");
        require(ScanActionLabel.Text=="SCAN MARKET OFFERS" && ScanIntroduction.Text.Contains("F9")
            && GreenLegend.Text=="BEST" && RedLegend.Text=="LOWEST" && OrangeLegend.Text=="MIDDLE","Market Home explains relative penetration without inventory SELL wording");
        require(InventoryThresholdControls.Visibility==Visibility.Collapsed && _settings.MinimumPenetration==35,"Market hides irrelevant inventory cutoff without changing saved 35");
        RenderWindow(this,directory,"market-home.png",380,620);
        // Explicitly synthetic WPF typography: this measures native OCR integration,
        // not recognition accuracy on the user's unavailable original market PNG.
        var visual=new DrawingVisual();
        var items=_activeVisualItems.Where(i=>!i.IsPack).ToArray();
        string[] codes={"HP","FMJ","RRLP","M856","Warmage","M855","M855A1"};
        var source=codes.Select(c=>items.Single(i=>i.Code==c && i.Calibre=="5.56x45")).ToArray();
        using(var drawing=visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(24,30,29)),null,new Rect(0,0,1400,720));
            void Text(string value,int x,int y,double font=19,bool bold=false)=>drawing.DrawText(
                new FormattedText(value,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Arial"),FontStyles.Normal,bold?FontWeights.Bold:FontWeights.Normal,FontStretches.Normal),
                    font,new SolidColorBrush(Color.FromRgb(223,226,216)),1),new Point(x,y));
            Text("SYNTHETIC OCR TEST — NOT A GAME SCREENSHOT",25,10,15);
            for(int n=0;n<source.Length;n++)
            {
                int y=65+n*85;
                drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(35,41,39)),new Pen(Brushes.Black,1),new Rect(0,y-8,1400,80));
                Text(n==0?"Jaeger":"Peacekeeper",55,y+15);
                Text(source[n].FullName,260,y,19,true);
                Text("Total 230000 (limit 360)",260,y+27,16);
                Text("Ammo > Rounds",260,y+47,12);
                Text((n+1)+" $",930,y+17,23);
                Text(n==6?"LOCKED":"PURCHASE",1150,y+15);
            }
        }
        var bitmap=new RenderTargetBitmap(1400,720,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
        string path=Path.Combine(directory,"market-synthetic-input.png");
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var output=File.Create(path)) encoder.Save(output);
        using var capture=Capture.FromFile(path);
        var words=await Task.Run(()=>new MarketScanner().Read(BitmapPixels.Read(capture.Image),CancellationToken.None));
        File.WriteAllText(Path.Combine(directory,"market-native-words.json"),JsonSerializer.Serialize(words,new JsonSerializerOptions {WriteIndented=true}));
        var offers=MarketRecognition.Recognize(words,items,new(1400,720));
        var scan=new MarketScan(offers,"Synthetic WPF native OCR test; bundled PvP stats dated 2026-11-14");
        File.WriteAllText(Path.Combine(directory,"market-synthetic-result.json"),JsonSerializer.Serialize(scan,new JsonSerializerOptions {WriteIndented=true}));
        require(offers.Count==7 && offers.All(o=>o.Item is not null),"Actual Windows native OCR resolves all seven complete synthetic market titles and calibres");
        require(offers.Single(o=>o.Best).Item?.Code=="M855" && offers.Single(o=>o.Band==MarketBand.Low).Item?.Code=="Warmage",
            "Actual native market scan ranks M855 green and Warmageddon red");
        require(offers.Count(o=>o.Band==MarketBand.Middle)==4 && offers.Single(o=>o.Item?.Code=="M855A1").Availability==MarketAvailability.Locked,
            "Actual native market scan gives four intermediate oranges and excludes locked M855A1");
        var preview=new ScreenshotPreviewWindow(capture,new ScanSummary(MarketHits(scan),offers.Count,0),
            "SYNTHETIC OCR TEST: highest green, intermediate orange, lowest red; locked grey. Not real-game accuracy.") {Owner=this};
        try {preview.Show();RenderWindow(preview,directory,"market-synthetic-overlays.png",1400,820);}
        finally {preview.Close();}
        // Verify existing click-through drawing path also accepts market captions.
        var overlay=new OverlayWindow(new(0,0,1400,720),MarketHits(scan));
        try
        {
            overlay.Show();await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            require(!overlay.IsHitTestVisible && overlay.Topmost && !overlay.ShowActivated,"Market uses the existing nonactivating click-through topmost overlay");
            var captions=Descendants((DependencyObject)overlay.Content).OfType<TextBlock>().Select(t=>t.Text).ToArray();
            require(captions.Contains("Pen 31 · BEST VISIBLE") && captions.Contains("Pen 3 · LOWER PEN") && captions.Contains("Pen 44 · LOCKED"),
                "Actual market overlay renders explicit penetration and best/lowest/locked captions");
        }
        finally {overlay.Close();}
        _lastMarket=scan;_lastBounds=new(0,0,1400,720);ShowMarketOverlay();
        require(_overlayMode==OverlayMode.RedGreenOrange && _overlay is not null && ScanActionLabel.Text=="HIDE HIGHLIGHTS",
            "Market displays all rank colours together on the first completed scan");
        await ToggleOverlayAsync();
        require(_overlayMode==OverlayMode.Off && _overlay is null && _lastMarket is null,
            "Market next hotkey action hides and discards its static result without another capture");
        using(var cts=new CancellationTokenSource())
        {
            _running=cts;var progress=TrackMarketScan(cts);progress.Report(new(1,2));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            require(ScanProgressBar.Value==50 && SettingsProgressBar.Value==50,"Market progress counts one of two completed native OCR passes");
            ScanTargetBox.SelectedIndex=0;progress.Report(new(2,2));
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            require(cts.IsCancellationRequested && ScanProgressBar.Visibility==Visibility.Collapsed,
                "Changing target cancels the market scan and rejects stale progress");
            _running=null;UpdateScanAction();
        }
        ScanTargetBox.SelectedIndex=0;UpdateLayout();
        require(_settings.MinimumPenetration==35 && GreenLegend.Text=="KEEP" && ScanActionLabel.Text=="SCAN INVENTORY",
            "Returning to Inventory restores original rules and action labels");
    }
}
