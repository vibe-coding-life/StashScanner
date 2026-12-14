using System.Drawing;
using OpenCvSharp;
using OpenCvSharp.Extensions;
using StashLens.Recognition;

namespace StashLens.Services;
public sealed partial class MarketScanner
{
    internal static IReadOnlyList<Rectangle> HoverTooltipRegions(Bitmap image,System.Drawing.Point cursor,float scale)
    {
        var search=Rectangle.Intersect(new Rectangle(cursor.X-(int)(900*scale),cursor.Y-(int)(190*scale),(int)(1800*scale),(int)(350*scale)),new Rectangle(0,0,image.Width,image.Height));
        if(search.Width<10||search.Height<10)return [];
        using var cropped=image.Clone(search,System.Drawing.Imaging.PixelFormat.Format24bppRgb);using var area=cropped.ToMat();
        using var colour=area.Channels()==4?area.CvtColor(ColorConversionCodes.BGRA2BGR):area.Clone();
        using var dark=colour.InRange(new Scalar(0,0,0),new Scalar(40,40,40));
        using var kernel=Cv2.GetStructuringElement(MorphShapes.Rect,new OpenCvSharp.Size(3,3));
        using var separated=new Mat();Cv2.Erode(dark,separated,kernel);
        using var gray=colour.CvtColor(ColorConversionCodes.BGR2GRAY);using var edges=new Mat();Cv2.Canny(gray,edges,25,70);
        // External black components can merge with the inventory background. The
        // enclosing gray border also supplies a rectangle, even in that case.
        var proposed=dark.FindContoursAsArray(RetrievalModes.List,ContourApproximationModes.ApproxSimple)
            .Concat(separated.FindContoursAsArray(RetrievalModes.List,ContourApproximationModes.ApproxSimple)).Concat(edges.FindContoursAsArray(RetrievalModes.List,ContourApproximationModes.ApproxSimple)).Select(Cv2.BoundingRect)
            .Where(r=>r.Left>0&&r.Top>0&&r.Right<search.Width&&r.Bottom<search.Height)
            .Where(r => r.Width <= 850 * scale && r.Height >= 18 * scale && r.Height <= 110 * scale)
            .Where(r =>
            {
                int horizontalGap = Math.Max(0, Math.Max(r.Left + search.X - cursor.X, cursor.X - r.Right - search.X));
                int verticalGap = Math.Max(0, Math.Max(r.Top + search.Y - cursor.Y, cursor.Y - r.Bottom - search.Y));
                if (horizontalGap > 120 * scale || verticalGap > 100 * scale) return false;
                if (r.Width >= 75 * scale && r.Width >= r.Height * 2.4) return true;

                // Short item names use narrower popups close to the cursor.
                return r.Height >= 30 * scale && r.Height <= 48 * scale && r.Width >= 52 * scale
                    && r.Width >= r.Height * 1.4 && horizontalGap <= 24 * scale && verticalGap <= 24 * scale;
            })
            .Where(r=>
            {
                int count=0,black=0;
                for(int y=r.Top+3;y<r.Bottom-3;y+=3)for(int x=r.Left+3;x<r.Right-3;x+=5)
                {count++;if(gray.At<byte>(y,x)<=48)black++;}
                return count>0&&black>=count*.75;
            }).Select(r=>new Rectangle(r.X+search.X,r.Y+search.Y,r.Width,r.Height))
            .OrderBy(r=>Math.Max(0,r.Left-cursor.X)+Math.Abs(r.Bottom-cursor.Y)).ToArray();
        var result=new List<Rectangle>();
        foreach(var rectangle in proposed)
        {
            if(result.Any(other=>Rectangle.Intersect(other,rectangle).Width*(double)Rectangle.Intersect(other,rectangle).Height>=Math.Min(other.Width*other.Height,rectangle.Width*rectangle.Height)*.90))continue;
            result.Add(rectangle);if(result.Count==3)break;
        }
        return result;
    }
    internal static (ItemMatch Match,IReadOnlyList<MarketWord> Words) ReadNearItemTooltip(Bitmap image,System.Drawing.Point cursor,float scale,IReadOnlyList<ItemQuote> items,CancellationToken token,ItemTextSession? session=null,IProgress<string>? progress=null)
    {
        var candidates=HoverTooltipRegions(image,cursor,scale);var words=new List<MarketWord>();
        if(candidates.Count>0)progress?.Report("Reading item tooltip…");
        foreach(var rectangle in candidates)
        {
            token.ThrowIfCancellationRequested();var inside=rectangle;inside.Inflate(-(int)(5*scale),-(int)(3*scale));
            if(inside.Width<2||inside.Height<2)continue;
            using var textBitmap=image.Clone(inside,System.Drawing.Imaging.PixelFormat.Format24bppRgb);var pixels=BitmapPixels.Read(textBitmap);
            int left=inside.Right,top=inside.Bottom,right=inside.Left,bottom=inside.Top;
            for(int y=inside.Top;y<inside.Bottom;y++)for(int x=inside.Left;x<inside.Right;x++)
            {
                if(pixels.Luma(x-inside.X,y-inside.Y)<60)continue;
                left=Math.Min(left,x);top=Math.Min(top,y);right=Math.Max(right,x);bottom=Math.Max(bottom,y);
            }
            var text=right>=left&&bottom>=top?Rectangle.FromLTRB(left,top,right+1,bottom+1):inside;
            // The real Liberator trace loses zero's slash/edge detail in the
            // tight first crop. Preserve surrounding glyph pixels first.
            var result=ReadItemTextRegions(image,[inside,text],items,true,token,session);words.AddRange(result.Words);if(result.Match.Item is not null)return result;
        }
        return(new(null,candidates.Count==0?"No black full-name tooltip visible near cursor":"Full tooltip text not confirmed",Rectangle.Empty),words);
    }
}
