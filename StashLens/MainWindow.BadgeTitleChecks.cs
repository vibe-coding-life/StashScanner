using System.Drawing;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckWishlistMasksAsync(string directory,Action<bool,string> require)
    {
        // Generated badge overlays on original full reference PNGs test pixel
        // exclusion only. They are not the user's unavailable latest game frames.
        var rows=new List<object>();
        foreach(string label in new[]{"FCond","L1","SJ9","eTG-c","Trimadol"})
        {
            var item=_items.Items.Single(i=>i.ShortName==label);
            using var original=new Bitmap(Path.Combine(ItemImageData.Icons,item.Id+".png"));
            foreach(bool rotated in item.Width!=item.Height?new[]{false,true}:new[]{false})
            {
                using var icon=(Bitmap)original.Clone();if(rotated)icon.RotateFlip(RotateFlipType.Rotate90FlipNone);
                using var scene=new Bitmap(icon.Width+32,icon.Height+32);
                using(var graphics=Graphics.FromImage(scene)){graphics.Clear(Color.FromArgb(32,35,34));graphics.DrawImageUnscaled(icon,16,16);}
                var bounds=new Rectangle(16,16,icon.Width,icon.Height);var cursor=new Point(bounds.Left+bounds.Width/2,bounds.Top+bounds.Height/2);
                using var matcher = new FullSourceItemMatcher(ItemImageIndex.Load(ItemImageData.Icons, [item], false, default).Files, [item]);
                var before=await Task.Run(()=>matcher.Match(scene,bounds,cursor,1,true,CancellationToken.None));
                using(var graphics=Graphics.FromImage(scene))
                {
                    var badge=ItemBadgeRegion.BottomLeft(icon.Width,icon.Height);badge.Offset(16,16);
                    graphics.FillRectangle(Brushes.White,badge);graphics.DrawRectangle(Pens.Cyan,badge.X,badge.Y,badge.Width-1,badge.Height-1);
                }
                var after=await Task.Run(()=>matcher.Match(scene,bounds,cursor,1,true,CancellationToken.None));
                rows.Add(new {label,rotated,Before=before,After=after});
                require(before is not null&&after is not null&&before.Id==item.Id&&after.Id==item.Id&&Math.Abs(before.Score-after.Score)<.001,
                    "Generated bottom-left badge does not change full original pixel comparison: "+label+(rotated?" rotated":""));
            }
        }
        File.WriteAllText(Path.Combine(directory,"wishlist-mask-generated.json"),System.Text.Json.JsonSerializer.Serialize(rows,new System.Text.Json.JsonSerializerOptions {WriteIndented=true}));
    }

    private async Task CheckTraderPriceMaskAsync(Action<bool, string> require)
    {
        var item = _items.Items.Single(i => i.ShortName == "FCond");
        var path = Path.Combine(Environment.CurrentDirectory, "tests/fixtures/trader-ammo-sell/euro-trader-price.png");
        using var corner = new Bitmap(path);
        using var icon = new Bitmap(Path.Combine(ItemImageData.Icons, item.Id + ".png"));
        var bounds = new Rectangle(16, 16, icon.Width, icon.Height);
        using var scene = new Bitmap(icon.Width + 32, icon.Height + 32);
        using (var graphics = Graphics.FromImage(scene))
        {
            graphics.Clear(Color.FromArgb(32, 35, 34));
            graphics.DrawImageUnscaled(icon, bounds.Location);
            // Generated test scene with the original euro price pixels.
            foreach (var band in new Rectangle[] { new(0, 0, corner.Width, 15), new(0, 15, 17, 4) })
            {
                using var pixels = corner.Clone(band, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                graphics.DrawImageUnscaled(pixels, bounds.Left + band.X, bounds.Top + band.Y);
            }
        }
        var title = MarketScanner.ReadLocatedItemTitle(scene, bounds, 1, [item], CancellationToken.None);
        require(title.Match.Item is null && title.Words.Count == 0 && title.Match.Reason == "Trader price occupies the item caption",
            "The original euro price is recognized before native item title OCR");
        require(BitmapPixels.FindTraderPriceOrigin(scene, new Point(16, scene.Height + 4), 1) is null,
            "An item corner touching the screen edge leaves no price crop");

        var cursor = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
        using var matcher = new FullSourceItemMatcher(ItemImageIndex.Load(ItemImageData.Icons, [item], false, default).Files, [item]);
        var result = await Task.Run(() => matcher.Match(scene, bounds, cursor, 1, true, CancellationToken.None));
        require(result is not null && result.Id == item.Id && result.Bounds == bounds && result.Score >= .99,
            "The remaining item artwork matches at the price badge's location");
    }
}
