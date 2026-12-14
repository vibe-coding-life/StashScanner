using System.Drawing;

namespace StashLens.Recognition;

/// <summary>Game UI markers that can cover an item's original artwork.</summary>
public static class ItemBadgeRegion
{
    public static Rectangle BottomLeft(int width,int height)
    {
        int size=Math.Max(1,Math.Min(18,Math.Min(width/3,height/3)));
        return new(0,height-size,size,size);
    }

    /// <summary>The item origin inferred from a visible price badge in a native-scale corner crop.</summary>
    public static Point? TraderPriceOrigin(PixelImage corner) => TraderPriceLabel.FindTileOrigin(corner);
}
