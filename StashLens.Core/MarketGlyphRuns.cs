using System.Drawing;

namespace StashLens.Recognition;

public static class MarketGlyphRuns
{
    public static (Rectangle Prefix,Rectangle Digits)? SplitNumeric(PixelImage image,Rectangle word,int glyphCount,int prefixCount)
    {
        if(word.Left<0 || word.Top<0 || word.Right>image.Width || word.Bottom>image.Height || word.Width<=0 || word.Height<=0) return null;
        if(prefixCount<=0 || prefixCount>=glyphCount) return null;
        foreach(int threshold in new[]{100,140,180})
        {
            var groups=new List<(int Start,int End)>();int start=-1;
            for(int x=word.Left;x<=word.Right;x++)
            {
                bool ink=x<word.Right && Enumerable.Range(word.Top,word.Height).Any(y=>image.Luma(x,y)>=threshold);
                if(ink && start<0) start=x;
                if(!ink && start>=0){groups.Add((start,x));start=-1;}
            }
            if(groups.Count!=glyphCount) continue;
            int split=(groups[prefixCount-1].End+groups[prefixCount].Start)/2;
            return (Rectangle.FromLTRB(word.Left,word.Top,split,word.Bottom),Rectangle.FromLTRB(split,word.Top,word.Right,word.Bottom));
        }
        return null;
    }
}
