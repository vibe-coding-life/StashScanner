using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using StashLens.Models;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckLiveItemPathAsync(string directory,Action<bool,string> require)
    {
        var savedSettings = JsonSerializer.Deserialize<AppSettings>("{\"ItemImageFolder\":\"C:/existing-icons\",\"MinimumPenetration\":35}")!;
        require(savedSettings.ItemImageFolder == "C:/existing-icons" && savedSettings.MinimumPenetration == 35,
            "The selected item image folder and saved cutoff survive an upgrade");
        string previous = Path.Combine(App.DataFolder, "previous-cache-20261117");
        if(Directory.Exists(previous))throw new IOException("Unexpected old test-data folder");
        Directory.Move(ItemImageData.Root,previous);ItemImageData.MigratePreviousCache();
        require(ItemImageData.Ready&&!Directory.Exists(previous),"Existing full-quality image cache moves to an unbranded folder without a fresh download");
        bool oldInspection=_settings.ItemInspectionMode;int oldDetection=_settings.ItemDetectionMode,oldDisplay=_settings.ItemOverlayMode;
        try
        {
            _settings.ItemInspectionMode=true;_settings.ItemDetectionMode=0;_settings.ItemOverlayMode=0;
            using var original=new System.Drawing.Bitmap(Path.Combine(Environment.CurrentDirectory,"tests/fixtures/item-vision/inspection-headset.png"));
            var monitor = new System.Drawing.Rectangle(120, 80, 1920, 1080);
            var cursor = new System.Drawing.Point(monitor.X + 85, monitor.Y + 25);
            var bounds = ItemCapture.CursorBounds(monitor, monitor, cursor);
            var source = bounds;
            source.Offset(-monitor.X, -monitor.Y);
            using var frozen=new ScreenCapture(original.Clone(source,System.Drawing.Imaging.PixelFormat.Format24bppRgb),bounds,"prefetched-native-fixture",monitor);
            await Task.Delay(100);
            await LookupItemCoreAsync(cursor,true,CancellationToken.None,clickFrame:frozen);
            require(_lastDisplayedItem=="5b432b965acfc47a8774094e","Production click pipeline recognises the supplied Inspect title in a cursor crop");
            await _itemDiagnosticWrite;
            using var saved=JsonDocument.Parse(_lastItemScanJson!);
            require(saved.RootElement.GetProperty("CapturedAt").GetDateTimeOffset()==frozen.CapturedAt,"Click diagnostics retain the original frame timestamp across delayed processing");
            require(saved.RootElement.GetProperty("CaptureBounds").GetProperty("Width").GetInt32()==bounds.Width
                && saved.RootElement.GetProperty("Monitor").GetProperty("Width").GetInt32()==monitor.Width
                && saved.RootElement.GetProperty("Cursor").GetProperty("X").GetInt32()==cursor.X-bounds.X,
                "Cursor diagnostics record the captured region, its offset and independent monitor dimensions");
            require(saved.RootElement.GetProperty("Attempts").GetArrayLength()>0&&saved.RootElement.GetProperty("Capture").GetProperty("PixelSha256").GetString() is {Length:64},"Production diagnostics include rejection stages and a hash of the actual captured pixels");
            require(ItemScanHistory.Folders().Any(f=>File.Exists(Path.Combine(f.FullName,"captured-screen.png"))&&File.Exists(Path.Combine(f.FullName,"recognition.json"))),"Detailed testing automatically retains matching screen and JSON history");
            string export=Path.Combine(directory,"item-support-export.zip");
            WriteItemScanZip(export,_lastItemScanImage!,_lastItemScanJson!,includeHistory:true);
            using(var archive=ZipFile.OpenRead(export))
            {
                using var input=archive.GetEntry("captured-screen.png")!.Open();using var decoded=new System.Drawing.Bitmap(input);
                byte[] expected=BitmapPixels.Read(frozen.Image).Rgb,actual=BitmapPixels.Read(decoded).Rgb;
                require(expected.AsSpan().SequenceEqual(actual),"Support ZIP preserves every captured RGB pixel without resizing or lossy compression");
                using var reader=new StreamReader(archive.GetEntry("recognition.json")!.Open());
                require(reader.ReadToEnd()==_lastItemScanJson&&archive.Entries.Any(e=>e.FullName.StartsWith("history/")),"One support ZIP includes the matching current log and recent scan history");
            }
            string before=_lastItemScanJson!;
            using var blank=new ScreenCapture(new System.Drawing.Bitmap(bounds.Width,bounds.Height),bounds,"blank-test-frame",monitor);
            await LookupItemCoreAsync(cursor,true,CancellationToken.None,inspectionPoll:true,clickFrame:blank);
            await _itemDiagnosticWrite;
            require(_lastItemScanJson==before,"An empty automatic inspection poll does not overwrite clicked-frame support evidence");
            using var inspection=JsonDocument.Parse(File.ReadAllText(Path.Combine(App.DataFolder,"last-item-inspection-recognition.json")));
            require(inspection.RootElement.GetProperty("Attempts").EnumerateArray().Any(a=>a.GetProperty("Stage").GetString()=="inspection detection"),"An unrecognised inspection still records marker-detection evidence in its own log");
        }
        finally
        {
            _settings.ItemInspectionMode=oldInspection;_settings.ItemDetectionMode=oldDetection;_settings.ItemOverlayMode=oldDisplay;
            _itemCard?.Close();_itemCard=null;
        }
    }
}
