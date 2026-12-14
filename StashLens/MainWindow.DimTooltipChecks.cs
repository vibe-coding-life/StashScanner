using System.Drawing;
using System.Text.Json;
using StashLens.Services;

namespace StashLens;
public partial class MainWindow
{
    private async Task CheckDimTooltipNamesAsync(string directory,ItemVisionReader reader,Action<bool,string> require)
    {
        using(var actualTooltip=new Bitmap(Path.Combine(Environment.CurrentDirectory,"tests/fixtures/item-vision/user-liberator-tooltip.png")))
        {
            var result=await Task.Run(()=>MarketScanner.ReadItemTextRegions(actualTooltip,[new(0,0,actualTooltip.Width,actualTooltip.Height)],_items.Items,true,CancellationToken.None));
            File.WriteAllText(Path.Combine(directory,"tooltip-liberator-real-user-crop.json"),JsonSerializer.Serialize(new {Scope="Exact PNG crop from uploaded failed click log, not a generated tooltip",result.Match,result.Words},new JsonSerializerOptions {WriteIndented=true}));
            require(result.Match.Item?.Id=="66b5f68de98be930d701c00e","Exact failed user Liberator crop reads the actual 2.0/FDE full name with native OCR and no image index or number correction");
        }
        var results=new List<object>();
        foreach(string label in new[]{"Relax","SJ6","SJ9","Trimadol","Surv12"})
        {
            var item=_items.Items.Single(i=>i.ShortName==label);
            using var image=new Bitmap(1100,460);
            using(var g=Graphics.FromImage(image))
            using(var font=new Font("Arial",12,System.Drawing.FontStyle.Regular,GraphicsUnit.Pixel))
            using(var panel=new SolidBrush(Color.FromArgb(5,8,8)))
            using(var ink=new SolidBrush(Color.FromArgb(62,67,68)))
            {
                g.Clear(Color.FromArgb(18,22,20));
                int width=(int)Math.Ceiling(g.MeasureString(item.Name,font).Width)+28;
                g.FillRectangle(panel,245,145,width,38);g.DrawRectangle(Pens.Gray,245,145,width,38);
                g.DrawString(item.Name,font,ink,257,155);
            }
            var result=await Task.Run(()=>reader.Read(image,new(1920,1080),new(180,170),true,true,false,true,CancellationToken.None,tooltipOnly:true));
            results.Add(new {label,Expected=item.Id,Result=result});
            image.Save(Path.Combine(directory,"tooltip-dim-"+label+"-generated.png"),System.Drawing.Imaging.ImageFormat.Png);
            File.WriteAllText(Path.Combine(directory,"tooltip-dim-generated.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions {WriteIndented=true}));
            require(result.Match.Item?.Id==item.Id&&result.Method=="Item tooltip","Dim smaller full tooltip identifies "+label+" without an icon index");
        }
        using(var unknown=new Bitmap(1100,460))
        {
            using(var g=Graphics.FromImage(unknown))
            using(var font=new Font("Arial",14,System.Drawing.FontStyle.Regular,GraphicsUnit.Pixel))
            {
                g.Clear(Color.FromArgb(18,22,20));g.FillRectangle(Brushes.Black,245,145,310,38);g.DrawRectangle(Pens.Gray,245,145,310,38);
                g.DrawString("Relaxation room key X",font,Brushes.LightGray,257,155);
            }
            var result=await Task.Run(()=>reader.Read(unknown,new(1920,1080),new(180,170),true,false,false,false,CancellationToken.None,tooltipOnly:true));
            require(result.Match.Item is null,"A clearly rendered unknown tooltip suffix remains unconfirmed after letter recovery");
        }
        var indexed=await ReaderAsync();
        if(!indexed.IconsReady)await Task.Run(()=>indexed.InitializeIcons(ItemImageData.Icons,false,CancellationToken.None));
        using var original=new Bitmap(Path.Combine(Environment.CurrentDirectory,"tests/fixtures/item-vision/medical-backpack.png"));
        using var composite=new Bitmap(1280,720);
        using(var g=Graphics.FromImage(composite))
        using(var font=new Font("Arial",14,System.Drawing.FontStyle.Regular,GraphicsUnit.Pixel))
        {
            g.Clear(Color.FromArgb(18,22,20));g.DrawImageUnscaled(original,0,0);
            g.FillRectangle(Brushes.Black,220,75,310,39);g.DrawRectangle(Pens.Gray,220,75,310,39);
            g.DrawString("Unconfirmed medical injector",font,Brushes.LightGray,230,85);
        }
        composite.Save(Path.Combine(directory,"tooltip-caption-fallback-generated-composite.png"),System.Drawing.Imaging.ImageFormat.Png);
        var fallback=await Task.Run(()=>indexed.Read(composite,new(1920,1080),new(130,140),true,true,false,true,CancellationToken.None,allowInspectionFallback:false,tooltipOnly:true,allowVisibleTooltipFallback:true));
        File.WriteAllText(Path.Combine(directory,"tooltip-caption-fallback-generated-composite.json"),JsonSerializer.Serialize(fallback,new JsonSerializerOptions {WriteIndented=true}));
        require(fallback.Match.Item?.Id=="544fb3f34bdc2d03748b456a"&&fallback.Attempts!.Any(a=>a.Stage=="visible tooltip fallback"),"An unreadable full tooltip reaches the real frame's independently read Morphine caption in the first hover attempt, using the same pixels");
        bool detailed=_settings.DetailedItemDiagnostics;var sampledAt=_lastHoverDiagnostic;
        try
        {
            _settings.DetailedItemDiagnostics=true;_lastHoverDiagnostic=DateTime.UtcNow;
            var before=ItemScanHistory.Folders().Select(f=>f.Name).ToHashSet(StringComparer.Ordinal);
            using var frame=new ScreenCapture((Bitmap)original.Clone(),new(0,0,original.Width,original.Height),"[PRIORITIZED FAILURE HISTORY TEST]");
            string json=JsonSerializer.Serialize(new {Test="final-failed-hover",frame.CapturedAt});
            QueueItemScanHistory(frame,json,false,true,prioritize:true);await _itemDiagnosticWrite;
            var saved=ItemScanHistory.Folders().FirstOrDefault(f=>!before.Contains(f.Name));
            require(saved is not null&&File.ReadAllText(Path.Combine(saved.FullName,"recognition.json"))==json,"A final failed hover is retained even within five seconds of another sampled hover");
            using var pixels=new Bitmap(Path.Combine(saved!.FullName,"captured-screen.png"));
            require(BitmapPixels.Read(pixels).Rgb.SequenceEqual(BitmapPixels.Read(original).Rgb),"Prioritized failure history retains the exact source frame paired with its failure log");
        }
        finally{_settings.DetailedItemDiagnostics=detailed;_lastHoverDiagnostic=sampledAt;}
    }
}
