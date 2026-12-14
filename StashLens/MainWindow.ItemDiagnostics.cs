using System.IO.Compression;
using System.Windows;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private System.Drawing.Bitmap? _lastItemScanImage;
    private string? _lastItemScanJson;
    private readonly SemaphoreSlim _itemDiagnosticGate=new(1,1);
    private Task _itemDiagnosticWrite=Task.CompletedTask;
    private DateTime _lastInspectionDiagnostic,_lastHoverDiagnostic;
    private void SaveCapturedDiagnostic(string stem,ScreenCapture capture,object evidence)
    {
        if(!_settings.DetailedItemDiagnostics)return;
        // Called on a worker, once per requested ammo scan/trader sync. These are
        // the exact already-captured pixels, never an additional screen capture.
        _itemDiagnosticGate.Wait();
        try
        {
            Directory.CreateDirectory(DataFolder);
            using var png=new MemoryStream();capture.Image.Save(png,System.Drawing.Imaging.ImageFormat.Png);
            if(png.Length>24*1024*1024)return;
            var bytes=png.ToArray();
            string json=System.Text.Json.JsonSerializer.Serialize(new {capture.CapturedAt,capture.Bounds,capture.MonitorDevice,
                Version=AppBranding.BuildVersion,ScreenshotSha256=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)),Evidence=evidence});
            File.WriteAllBytes(Path.Combine(DataFolder,stem+".png"),bytes);
            File.WriteAllText(Path.Combine(DataFolder,stem+".json"),json);
        }
        catch(Exception error) when(Recognition.FailureDiagnostics.IsRecoverable(error))
        {Recognition.FailureDiagnostics.TryWrite(App.ErrorLogPath,"Save captured diagnostic",error);}
        finally {_itemDiagnosticGate.Release();}
    }
    private void DetailedItemLogs_Changed(object sender,RoutedEventArgs e)
    {
        if(!_formReady)return;_settings.DetailedItemDiagnostics=DetailedItemLogsBox.IsChecked==true;_settings.Save();
    }
    private void QueueItemScanHistory(ScreenCapture capture,string json,bool inspection,bool hover=false,bool prioritize=false)
    {
        if(!_settings.DetailedItemDiagnostics||_closing)return;
        if(!prioritize&&inspection&&DateTime.UtcNow-_lastInspectionDiagnostic<TimeSpan.FromSeconds(5))return;
        if(inspection)_lastInspectionDiagnostic=DateTime.UtcNow;
        if(!prioritize&&hover&&DateTime.UtcNow-_lastHoverDiagnostic<TimeSpan.FromSeconds(5))return;
        if(hover)_lastHoverDiagnostic=DateTime.UtcNow;
        var copy=(System.Drawing.Bitmap)capture.Image.Clone();
        _itemDiagnosticWrite=SaveAsync();
        async Task SaveAsync()
        {
            using(copy)
            {
                await _itemDiagnosticGate.WaitAsync();
                try{await Task.Run(()=>ItemScanHistory.Save(copy,json));}
                catch(Exception error) when(Recognition.FailureDiagnostics.IsRecoverable(error))
                {Recognition.FailureDiagnostics.TryWrite(Path.Combine(DataFolder,"item-diagnostic-write-error.txt"),"Saving item diagnostics",error);}
                finally{_itemDiagnosticGate.Release();}
            }
        }
    }
    private void RememberItemScan(ScreenCapture capture,string json)
    {
        var copy=(System.Drawing.Bitmap)capture.Image.Clone();
        _lastItemScanImage?.Dispose();_lastItemScanImage=copy;_lastItemScanJson=json;
    }
    private async void ExportItemScan_Click(object sender,RoutedEventArgs e)
    {
        if(_lastItemScanImage is null&&!ItemScanHistory.Folders().Any()&&!File.Exists(Path.Combine(DataFolder,"last-ammo-frame.json"))&&!File.Exists(Path.Combine(DataFolder,"last-trader-frame.json")))
        {ValueStateText.Text="Run an item/ammo scan or trader sync first, then save its details here.";return;}
        var dialog=new Microsoft.Win32.SaveFileDialog {Title="Save captured screen and recognition log",Filter="Diagnostic ZIP (*.zip)|*.zip",FileName=$"{AppBranding.DisplayName}-support.zip"};
        if(dialog.ShowDialog(this)!=true)return;
        using var image=_lastItemScanImage is null?null:(System.Drawing.Bitmap)_lastItemScanImage.Clone();string? json=_lastItemScanJson;
        try
        {
            ValueStateText.Text="Saving recent scan details…";
            await _itemDiagnosticGate.WaitAsync();
            try{await Task.Run(()=>WriteItemScanZip(dialog.FileName,image,json,includeHistory:true));}
            finally{_itemDiagnosticGate.Release();}
            ValueStateText.Text="Recent scan details saved locally. Review the captured screens before sharing the ZIP.";
        }
        catch(Exception error) when(Recognition.FailureDiagnostics.IsRecoverable(error))
        {ValueStateText.Text="Could not save scan details: "+error.GetBaseException().Message;}
    }
    internal static void WriteItemScanZip(string destination,System.Drawing.Bitmap? image,string? json,bool includeHistory=false)
    {
        using var file=new FileStream(destination,FileMode.Create,FileAccess.Write,FileShare.None);
        using var archive=new ZipArchive(file,ZipArchiveMode.Create);
        using var png=new MemoryStream();image?.Save(png,System.Drawing.Imaging.ImageFormat.Png);
        if(image is not null)using(var output=archive.CreateEntry("captured-screen.png",CompressionLevel.NoCompression).Open()){png.Position=0;png.CopyTo(output);}
        long screenshotBytes=png.Length;
        if(includeHistory)
            foreach(string stem in new[]{"last-ammo-frame","last-trader-frame"})
                foreach(string extension in new[]{".json",".png"})
                {
                    string path=Path.Combine(DataFolder,stem+extension);
                    if(!File.Exists(path))continue;
                    long size=new FileInfo(path).Length;if(size>24*1024*1024)continue;
                    if(extension==".png"){if(screenshotBytes+size>ItemScanHistory.MaximumScreenshotBytes)continue;screenshotBytes+=size;}
                    archive.CreateEntryFromFile(path,"scans/"+stem+extension,CompressionLevel.Optimal);
                }
        if(includeHistory)
            foreach(var folder in ItemScanHistory.Folders())
                foreach(string name in new[]{"recognition.json","captured-screen.png"})
                {
                    string path=Path.Combine(folder.FullName,name);if(!File.Exists(path))continue;
                    if(name.EndsWith(".png",StringComparison.Ordinal))
                    {long bytes=new FileInfo(path).Length;if(screenshotBytes+bytes>ItemScanHistory.MaximumScreenshotBytes)continue;screenshotBytes+=bytes;}
                    archive.CreateEntryFromFile(path,"history/"+folder.Name+"/"+name,CompressionLevel.Optimal);
                }
        if(json is not null)using(var writer=new StreamWriter(archive.CreateEntry("recognition.json",CompressionLevel.Optimal).Open()))writer.Write(json);
        foreach(string name in new[]{"item-recognition-error.txt","item-diagnostic-write-error.txt","item-image-setup-error.txt","item-image-setup.json","last-item-click-recognition.json","last-item-hover-recognition.json","last-item-failed-recognition.json","last-item-manual-recognition.json","last-item-inspection-recognition.json","last-recognition.json","last-ocr-diagnostics.txt","last-trader-sync.json","last-startup.txt","settings.json","ammo-current.json"})
        {
            string path=Path.Combine(DataFolder,name);
            if(File.Exists(path)&&new FileInfo(path).Length<=1024*1024)archive.CreateEntryFromFile(path,"errors/"+name,CompressionLevel.Optimal);
        }
        using(var writer=new StreamWriter(archive.CreateEntry("README.txt").Open()))writer.Write("This local diagnostic contains the latest captured item screen and available paired ammo/trader screenshots with SHA256-bound logs, current settings/ammo metadata and recent testing history. Up to 40 metadata records are retained. Older screenshots are pruned at 24 MiB; automatic inspection history is sampled every five seconds. No upload was performed. Review the images before sharing this ZIP.");
    }
}
