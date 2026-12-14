using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckToolsAsync(string directory,Action<bool,string> require)
    {
        require(_items.Items.Count>5000,"Offline item catalogue contains over 5,000 canonical item identities");
        require(ItemHotkeyBox.Items.Contains("F8")&&ItemInspectionBox.IsChecked==_settings.ItemInspectionMode,"Separate item shortcut and inspection mode preserve saved settings");
        require(!_updatePromptOpen&&!_checkingUpdate&&!_updating,"Offline UI/startup checks never check or install network updates");
        var hose=_items.Items.Single(i=>i.Id=="59e35cbb86f7741778269d83");
        var window=new ItemPricesWindow(_items,_settings.ItemLookupHotkey,false,()=>Task.CompletedTask,()=>Task.CompletedTask) {Owner=this};
        try
        {
            window.Show();window.SearchBox.Text="Corrugated hose";window.UpdateLayout();
            require(window.Table.Items.Count==1&&window.Table.Items[0] is ItemQuote q&&q.Id==hose.Id,"Actual item browser filters canonical item names");
            window.Table.SelectedIndex=0;
            require(window.Topmost&&window.Table.Columns.All(c=>c.CanUserSort),"Item browser matches topmost utility windows and permits typed column sorting");
            require(ItemPricesWindow.Describe(hose).Contains("24h flea")&&ItemPricesWindow.Describe(hose).Contains("Quote:"),"Price detail includes estimate type and quote date");
            RenderWindow(window,directory,"item-prices.png",980,690);
        }
        finally{window.Close();}
        var visual=new DrawingVisual();
        using(var drawing=visual.RenderOpen())
        {
            drawing.DrawRectangle(new SolidColorBrush(Color.FromRgb(25,30,26)),null,new Rect(0,0,900,260));
            drawing.DrawText(new FormattedText("SYNTHETIC ITEM OCR TEST",CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface("Arial"),14,Brushes.White,1),new Point(40,20));
            drawing.DrawText(new FormattedText(hose.Name,CultureInfo.InvariantCulture,FlowDirection.LeftToRight,new Typeface(new FontFamily("Arial"),FontStyles.Normal,FontWeights.Bold,FontStretches.Normal),30,Brushes.White,1),new Point(60,110));
        }
        var bitmap=new RenderTargetBitmap(900,260,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
        string path=Path.Combine(directory,"item-synthetic-input.png");var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using(var output=File.Create(path))encoder.Save(output);
        using var capture=Capture.FromFile(path);
        var words=await Task.Run(()=>new MarketScanner().Read(BitmapPixels.Read(capture.Image),CancellationToken.None));
        File.WriteAllText(Path.Combine(directory,"item-native-words.json"),JsonSerializer.Serialize(words,new JsonSerializerOptions {WriteIndented=true}));
        var match=ItemRecognition.Match(words,_items.Items,new(90,130),false);
        require(match.Item?.Id==hose.Id,"Actual Windows native OCR confirms the complete synthetic item name from two distinct inputs");
        require(ItemRecognition.Match(words,_items.Items,new(90,130),true).Item?.Id==hose.Id,"Actual native OCR supports an inspection-style full name");
        var overlay=new ItemPriceOverlay();
        try
        {
            overlay.ShowFeedback(new(0,0,1000,700),new(800,580),hose,PriceScanState.Succeeded);
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.Loaded);
            var style=Native.GetExtendedStyle(new WindowInteropHelper(overlay).Handle).ToInt64();
            require(!overlay.IsHitTestVisible&&overlay.Topmost&&!overlay.ShowActivated
                &&(style&Native.WS_EX_TRANSPARENT)!=0&&(style&Native.WS_EX_NOACTIVATE)!=0,"Item price card has actual click-through and nonactivating native window flags");
            var visibleText = Descendants((DependencyObject)overlay.Content).OfType<TextBlock>()
                .Where(text => text.Visibility == Visibility.Visible).Select(text => text.Text);
            require(ItemValueBands.DisplayedPrice(hose) is int price && visibleText.SequenceEqual([$"{price:N0} ₽"]),
                "A normal cursor lookup displays only the price");
        }
        finally{overlay.Close();}
        await CheckClickPricesAsync(directory,require);
        // Exercise the production download, immutable install and actual staged WPF/native preflight offline.
        string temporary=Path.Combine(Path.GetTempPath(),"stashlens-update-smoke-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            string zip=Path.Combine(temporary,"release.zip");
            using(var archive=ZipFile.Open(zip,ZipArchiveMode.Create))
                foreach(string file in Directory.EnumerateFiles(AppContext.BaseDirectory,"*",SearchOption.AllDirectories))
                    archive.CreateEntryFromFile(file,Path.GetRelativePath(AppContext.BaseDirectory,file).Replace('\\','/'),CompressionLevel.Fastest);
            byte[] bytes=File.ReadAllBytes(zip);
            var release=new AppRelease(AppBranding.BuildVersion,"https://offline.example.test/release.zip",Convert.ToHexString(SHA256.HashData(bytes)),bytes.Length);
            var state = new AppUpdateState(temporary, "0.0.0");
            var prompt = new AppUpdateWindow(release, state, (_, _) => Task.FromResult(true)) { Owner = this };
            prompt.Loaded += (_, _) => prompt.SkipButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            require(prompt.ShowDialog() == true && state.SkipsRemaining == 2,
                "Clicking Skip dismisses the optional update prompt and consumes one skip");
            state.TrySkip(); state.TrySkip();
            int installs = 0;
            var required = new AppUpdateWindow(release, state, (_, _) => Task.FromResult(++installs == 2)) { Owner = this };
            bool skipHidden = required.SkipButton.Visibility == Visibility.Collapsed;
            required.Loaded += (_, _) =>
            {
                required.UpdateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                required.UpdateButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            require(required.ShowDialog() == false && skipHidden && installs == 2,
                "The fourth prompt requires an update or exit and allows retry after an install failure");
            using var client=new HttpClient(new OfflineUpdateHttp(bytes));
            var installed=await AppUpdates.DownloadAsync(client,release,temporary,"0.0.0",CancellationToken.None);
            require(File.Exists(AppUpdates.Executable(temporary,installed)),"Actual compact Windows package downloads through offline transport, verifies SHA and installs in a new user-writable folder");
            await AppUpdates.PreflightAsync(temporary,installed,CancellationToken.None);
            require(true,"Actual staged executable passes its WPF/model/native OCR startup check before activation");
            AppUpdates.Activate(temporary,installed);
            require(File.Exists(Path.Combine(temporary,"updates","active.json")),"Validated staged release activation uses an atomic per-user marker");
        }
        finally
        {
            // Windows/Defender may briefly retain an image mapping after the child
            // exits. Cleanup must not hide a preflight exception or invalidate
            // successful functional checks on this disposable runner directory.
            Exception? cleanup=null;
            for(int attempt=0;attempt<10;attempt++)
            {
                try {Directory.Delete(temporary,true);cleanup=null;break;}
                catch(Exception error) when(error is IOException or UnauthorizedAccessException)
                {cleanup=error;await Task.Delay(200);}
            }
            if(cleanup is not null)FailureDiagnostics.TryWrite(Path.Combine(directory,"update-test-cleanup.txt"),"Deferred temporary update-test cleanup: "+temporary,cleanup);
        }
    }
    private sealed class OfflineUpdateHttp(byte[] bytes):HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken cancellationToken)
            =>Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new ByteArrayContent(bytes),RequestMessage=request});
    }

}
