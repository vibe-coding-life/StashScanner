using System.Drawing;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

/// <summary>Physical letter/digit runs. Formats propose crops, never characters.</summary>
public static class AmmoTitleParts
{
    public static (Rectangle Letters,Rectangle Digits)? Locate(PixelImage tile,string code)
    {
        var format=Regex.Match(code,@"^([A-Za-z]+)[ .-]?([0-9]+)$");
        if(!format.Success)return null;
        int letters=format.Groups[1].Length,digits=format.Groups[2].Length,height=Math.Max(5,(int)Math.Round(tile.Height*10d/62));
        bool Ink(int x,int y)
        {
            int p=(y*tile.Width+x)*3,a=tile.Rgb[p],b=tile.Rgb[p+1],c=tile.Rgb[p+2];
            return tile.Luma(x,y)>80&&Math.Max(a,Math.Max(b,c))-Math.Min(a,Math.Min(b,c))<=45;
        }
        int top=-1;
        for(int y=1;y<Math.Min(tile.Height-height,tile.Height/4);y++)
        {int count=Enumerable.Range(1,tile.Width-1).Count(x=>Ink(x,y));if(count>=3&&count<tile.Width*.85){top=y;break;}}
        if(top<0)return null;
        var runs=new List<(int Left,int Right)>();int start=-1;
        for(int x=1;x<=tile.Width;x++)
        {
            bool occupied=x<tile.Width&&Enumerable.Range(top,height).Any(y=>Ink(x,y));
            if(occupied&&start<0)start=x;
            if(!occupied&&start>=0)
            {
                var rows=Enumerable.Range(top,height).Where(y=>Enumerable.Range(start,x-start).Any(xx=>Ink(xx,y))).ToArray();
                if(rows.Length>0&&rows[^1]-rows[0]>=Math.Max(3,height*4/10))runs.Add((start,x));start=-1;
            }
        }
        if(runs.Count!=letters+digits)return null;
        return (new(runs[0].Left,top,runs[letters-1].Right-runs[0].Left,height),
            new(runs[letters].Left,top,runs[^1].Right-runs[letters].Left,height));
    }
    public static PixelImage Prepare(PixelImage tile,Rectangle bounds,int scale)
    {
        var original=tile.Crop(bounds);var rgb=new byte[original.Rgb.Length];
        for(int y=0;y<original.Height;y++)for(int x=0;x<original.Width;x++)
        {int p=(y*original.Width+x)*3;rgb[p]=rgb[p+1]=rgb[p+2]=(byte)(255-original.Luma(x,y));}
        var large=new PixelImage(original.Width,original.Height,rgb).Resize(original.Width*scale,original.Height*scale);
        const int pad=24;int width=large.Width+pad*2,height=large.Height+pad*2;
        var output=Enumerable.Repeat((byte)255,width*height*3).ToArray();
        for(int y=0;y<large.Height;y++)Array.Copy(large.Rgb,y*large.Width*3,output,((y+pad)*width+pad)*3,large.Width*3);
        return new(width,height,output);
    }
}
