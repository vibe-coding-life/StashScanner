using System.Drawing;
using System.Text.Json;
using StashLens.Services;

namespace StashLens;
public partial class MainWindow
{
    private async Task CheckFullTooltipPriorityAsync(string directory,Action<bool,string> require)
    {
        ShowGoonReport(new("Woods",DateTimeOffset.UtcNow.AddMinutes(-15),DateTimeOffset.UtcNow));
        UpdateLayout();
        RenderWindow(this,directory,"goons-footer.png",380,620);
        require(GoonStatus.FontSize==14&&GoonFooter.BorderThickness.Top==1&&GoonStatus.Inlines.OfType<System.Windows.Documents.Run>().Any(r=>r.Text=="Woods"&&r.FontWeight==System.Windows.FontWeights.Bold&&r.Foreground is System.Windows.Media.SolidColorBrush b&&b.Color.R>b.Color.G),"Goons footer has larger white text, bold red map and a top separator");
        using var reader=new ItemVisionReader(_items.Items); // No icon index: names must stand alone.
        var results=new List<object>();
        var requested=new[]{"L1","Trimadol","SJ9","SJ6","eTG-c","FCond","Surv12","Docs","Relax"};
        foreach(var item in _items.Items.Where(i=>requested.Contains(i.ShortName)||i.ShortName=="Liberator"))
        {
            string label=item.ShortName is "Liberator" or "Docs"?item.ShortName+"-"+item.Id:item.ShortName;
            using var image=new Bitmap(1000,420);
            using(var graphics=Graphics.FromImage(image))
            using(var font=new Font("Arial",14,System.Drawing.FontStyle.Regular,GraphicsUnit.Pixel))
            using(var background=new SolidBrush(Color.FromArgb(17,20,22)))
            using(var panel=new SolidBrush(Color.FromArgb(6,8,8)))
            using(var ink=new SolidBrush(Color.FromArgb(156,169,172)))
            using(var border=new Pen(Color.FromArgb(101,104,96)))
            {
                graphics.FillRectangle(background,0,0,image.Width,image.Height);
                for(int x=0;x<image.Width;x+=63)graphics.DrawLine(Pens.DimGray,x,0,x,image.Height);
                for(int y=0;y<image.Height;y+=63)graphics.DrawLine(Pens.DimGray,0,y,image.Width,y);
                int width=(int)Math.Ceiling(graphics.MeasureString(item.Name,font).Width)+26;
                graphics.FillRectangle(panel,218,119,width,39);graphics.DrawRectangle(border,218,119,width,39);
                // Break one dark border pixel so the black interior joins the inventory.
                graphics.FillRectangle(background,218,136,1,2);
                graphics.DrawString(item.Name,font,ink,230,130);
            }
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var result=await Task.Run(()=>reader.Read(image,new(1920,1080),new(145,145),true,true,false,true,CancellationToken.None,tooltipOnly:true));
            long milliseconds=watch.ElapsedMilliseconds;
            int hits=reader.TextCacheHits;watch.Restart();
            var cached=await Task.Run(()=>reader.Read(image,new(1920,1080),new(145,145),true,true,false,true,CancellationToken.None,tooltipOnly:true));
            results.Add(new {label,Expected=item.Id,Milliseconds=milliseconds,RepeatedMilliseconds=watch.ElapsedMilliseconds,Result=result});
            image.Save(Path.Combine(directory,"tooltip-"+label.Replace('-','_')+"-generated.png"),System.Drawing.Imaging.ImageFormat.Png);
            File.WriteAllText(Path.Combine(directory,"tooltip-priority-generated.json"),JsonSerializer.Serialize(results,new JsonSerializerOptions {WriteIndented=true}));
            require(result.Match.Item?.Id==item.Id&&result.Method=="Item tooltip"&&!reader.IconsReady,
                "Generated full black tooltip identifies "+label+" before icon fallback, beyond the old cursor-distance limit");
            require(cached.Match.Item?.Id==item.Id&&reader.TextCacheHits>hits&&cached.RawTitle==result.RawTitle,
                "Exact unchanged tooltip pixels reuse the native observations for "+label+"; the prior item at this cursor is not reused");
        }
        require(reader.TextEnginesLoaded is >0 and <=2,"Item OCR keeps at most the two lazily loaded original models rather than rebuilding engines per region");
        await CheckDimTooltipNamesAsync(directory,reader,require);
        var rifle=_items.Items.Single(i=>i.Id=="5a367e5dc4a282000e49738f");
        var screen=new Rectangle(0,0,1920,1080);
        foreach(int x in new[]{900,1850})
        {
            var cursor=new Point(x,500);
            var bounds=ItemCapture.CursorBounds(screen,screen,cursor);
            var local=new Point(cursor.X-bounds.X,cursor.Y-bounds.Y);
            using var pixels=new Bitmap(bounds.Width,bounds.Height,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            using(var graphics=Graphics.FromImage(pixels))
            using(var font=new Font("Arial",14,System.Drawing.FontStyle.Regular,GraphicsUnit.Pixel))
            {
                int left=x>1800?local.X-354:local.X+44;
                int top=local.Y-18;
                graphics.Clear(Color.FromArgb(24,27,29));
                graphics.FillRectangle(Brushes.Black,left,top,340,53);
                graphics.DrawRectangle(Pens.DimGray,left,top,340,53);
                graphics.DrawString(rifle.Name.Replace(" rifle","\nrifle"),font,Brushes.LightGray,left+10,top+8);
            }
            var result=await Task.Run(()=>reader.Read(pixels,screen.Size,local,true,false,false,false,CancellationToken.None,tooltipOnly:true));
            pixels.Save(Path.Combine(directory,$"generated-rsass-cursor-{x}.png"),System.Drawing.Imaging.ImageFormat.Png);
            require(result.Match.Item?.Id==rifle.Id&&result.Method=="Item tooltip",
                $"Generated wrapped rifle tooltip reads in a bounded cursor capture at x={x}");
        }
        using(var blank=new Bitmap(900,400))
        {
            using(var graphics=Graphics.FromImage(blank))graphics.Clear(Color.FromArgb(17,20,22));
            var missed=await Task.Run(()=>reader.Read(blank,new(1920,1080),new(145,145),true,false,false,false,CancellationToken.None,tooltipOnly:true,diagnosticPixels:true));
            var crop=missed.Attempts!.FirstOrDefault(a=>a.CropPngBase64 is not null);
            require(crop is not null&&Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Convert.FromBase64String(crop.CropPngBase64!)))==crop.CropSha256,"Failed hover JSON contains bounded exact lossless pixels with a matching checksum");
            require(!missed.HasTarget,"Empty background hover is distinguished from a failed detected item");
        }
        var wrapped=_items.Items.Single(i=>i.ShortName=="FP-100");
        using(var image=new Bitmap(1000,420))
        {
            using(var graphics=Graphics.FromImage(image))
            using(var font=new Font("Arial",14,System.Drawing.FontStyle.Regular,GraphicsUnit.Pixel))
            {
                graphics.Clear(Color.FromArgb(17,20,22));graphics.FillRectangle(Brushes.Black,218,119,170,52);graphics.DrawRectangle(Pens.Gray,218,119,170,52);
                graphics.DrawString("FP-100 filter",font,Brushes.LightGray,228,124);
                graphics.DrawString("absorber",font,Brushes.LightGray,228,143);
            }
            var result=await Task.Run(()=>reader.Read(image,new(1920,1080),new(145,145),true,true,false,true,CancellationToken.None,tooltipOnly:true));
            image.Save(Path.Combine(directory,"tooltip-wrapped-fp100-generated.png"),System.Drawing.Imaging.ImageFormat.Png);
            File.WriteAllText(Path.Combine(directory,"tooltip-wrapped-fp100-generated.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions {WriteIndented=true}));
            require(result.Match.Item?.Id==wrapped.Id&&result.Method=="Item tooltip"&&!reader.IconsReady,"Wrapped two-line full tooltip identifies FP-100 without an icon index");
        }
        using(var original=Capture.FromFile(Path.Combine(Environment.CurrentDirectory,"tests/fixtures/item-vision/user-ofz.png")))
        {
            var result=await Task.Run(()=>reader.Read(original.Image,new(1920,1080),new(809,512),true,true,false,true,CancellationToken.None,tooltipOnly:true));
            File.WriteAllText(Path.Combine(directory,"tooltip-real-ofz.json"),JsonSerializer.Serialize(result,new JsonSerializerOptions {WriteIndented=true}));
            require(result.Match.Item?.Id=="5d0379a886f77420407aa271"&&result.Method=="Item tooltip","Original user OFZ full-name tooltip identifies without an icon index");
        }
    }
}
