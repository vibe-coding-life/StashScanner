using System.Drawing;
using System.Text;

namespace StashLens.Recognition;

/// <summary>RGB pixels in physical screenshot coordinates; no desktop dependency.</summary>
public sealed class PixelImage(int width, int height, byte[] rgb)
{
    public int Width { get; } = width;
    public int Height { get; } = height;
    public byte[] Rgb { get; } = rgb.Length == checked(width * height * 3)
        ? rgb : throw new ArgumentException("Invalid RGB buffer");

    public int Luma(int x, int y)
    {
        int i = (y * Width + x) * 3;
        return (Rgb[i] * 299 + Rgb[i + 1] * 587 + Rgb[i + 2] * 114) / 1000;
    }

    public PixelImage Crop(Rectangle rect)
    {
        if (rect.Width <= 0 || rect.Height <= 0 || rect.Left < 0 || rect.Top < 0
            || rect.Right > Width || rect.Bottom > Height) throw new ArgumentOutOfRangeException(nameof(rect));
        var output = new byte[rect.Width * rect.Height * 3];
        for (int y = 0; y < rect.Height; y++)
            Array.Copy(Rgb, ((rect.Y + y) * Width + rect.X) * 3, output, y * rect.Width * 3, rect.Width * 3);
        return new(rect.Width, rect.Height, output);
    }

    public PixelImage Resize(int width, int height)
    {
        var data = new byte[width * height * 3];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < width; x++)
            {
                double sx = Math.Clamp((x + .5) * Width / width - .5, 0, Width - 1);
                double sy = Math.Clamp((y + .5) * Height / height - .5, 0, Height - 1);
                int xx = (int)sx, yy = (int)sy, nx = Math.Min(Width - 1, xx + 1), ny = Math.Min(Height - 1, yy + 1);
                double fx = sx - xx, fy = sy - yy;
                for (int c = 0; c < 3; c++)
                    data[(y * width + x) * 3 + c] = (byte)Math.Round(
                        Rgb[(yy * Width + xx) * 3 + c] * (1 - fx) * (1 - fy)
                        + Rgb[(yy * Width + nx) * 3 + c] * fx * (1 - fy)
                        + Rgb[(ny * Width + xx) * 3 + c] * (1 - fx) * fy
                        + Rgb[(ny * Width + nx) * 3 + c] * fx * fy);
            }
        return new(width, height, data);
    }

    public byte[] Pgm()
    {
        var header = Encoding.ASCII.GetBytes($"P5\n{Width} {Height}\n255\n");
        var output = new byte[header.Length + Width * Height];
        header.CopyTo(output, 0);
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++) output[header.Length + y * Width + x] = (byte)Luma(x, y);
        return output;
    }

    public static PixelImage PrepareLabel(PixelImage tile, int cutoff, int minimumRowPixels = 2)
        => PrepareLabelCore(tile,cutoff,minimumRowPixels,false,6,30);

    /// <summary>Retain the real antialiased strokes instead of binarizing tiny J/I descenders.</summary>
    public static PixelImage PrepareSoftLabel(PixelImage tile,int scale=4,int background=30)
    {
        if(scale is <1 or >12 || background is <0 or >=220) throw new ArgumentOutOfRangeException(nameof(scale));
        return PrepareLabelCore(tile,80,1,true,scale,background);
    }

    // A fallback caption crop. The silver projectile can touch the text band;
    // cap it at the native font height and discard short isolated tip fragments.
    public static PixelImage PrepareTightLabel(PixelImage tile,int scale=4,int background=30,int nativeHeight=8)
    {
        if(scale is <1 or >12 || background is <0 or >=220)throw new ArgumentOutOfRangeException(nameof(scale));
        if(nativeHeight is <8 or >10)throw new ArgumentOutOfRangeException(nameof(nativeHeight));
        int height=Math.Max(5,(int)Math.Round(tile.Height*nativeHeight/62d));
        int start=-1;
        bool Ink(int x,int y)
        {
            int p=(y*tile.Width+x)*3,a=tile.Rgb[p],b=tile.Rgb[p+1],c=tile.Rgb[p+2];
            return tile.Luma(x,y)>80&&Math.Max(a,Math.Max(b,c))-Math.Min(a,Math.Min(b,c))<=45;
        }
        for(int y=1;y<Math.Min(tile.Height/4,height+4);y++)
            if(Enumerable.Range(1,tile.Width-1).Count(x=>Ink(x,y)) is var count&&count>=3&&count<tile.Width*.85){start=y;break;}
        if(start<0||start+height>tile.Height)return new(1,1,[255,255,255]);
        var runs=new List<(int Left,int Right)>();int left=-1;
        for(int x=1;x<=tile.Width;x++)
        {
            bool occupied=x<tile.Width&&Enumerable.Range(start,height).Any(y=>Ink(x,y));
            if(occupied&&left<0)left=x;
            if(!occupied&&left>=0)
            {
                var rows=Enumerable.Range(start,height).Where(y=>Enumerable.Range(left,x-left).Any(xx=>Ink(xx,y))).ToArray();
                if(rows.Length>=Math.Max(3,height/2))runs.Add((left,x));left=-1;
            }
        }
        if(runs.Count==0)return new(1,1,[255,255,255]);
        int first=runs[0].Left,last=runs[^1].Right;
        var clean=new byte[(last-first)*height*3];
        for(int y=0;y<height;y++)for(int x=first;x<last;x++)for(int c=0;c<3;c++)
            clean[(y*(last-first)+x-first)*3+c]=runs.Any(r=>x>=r.Left&&x<r.Right)?tile.Rgb[((start+y)*tile.Width+x)*3+c]:(byte)background;
        // Reuse the existing colour/antialias handling with an isolated caption.
        int w=last-first;var scaled=new byte[w*height*3];
        for(int y=0;y<height;y++)for(int x=0;x<w;x++)
        {
            int i=(y*w+x)*3;int a=clean[i],b=clean[i+1],c=clean[i+2];
            double light=(a*299+b*587+c*114)/1000d;
            byte value=Math.Max(a,Math.Max(b,c))-Math.Min(a,Math.Min(b,c))<=45?(byte)Math.Round(255*(1-Math.Clamp((light-background)/(220-background),0,1))):(byte)255;
            scaled[i]=scaled[i+1]=scaled[i+2]=value;
        }
        var large=new PixelImage(w,height,scaled).Resize(w*scale,height*scale);const int pad=24;
        var output=Enumerable.Repeat((byte)255,(large.Width+pad*2)*(large.Height+pad*2)*3).ToArray();
        for(int y=0;y<large.Height;y++)Array.Copy(large.Rgb,y*large.Width*3,output,((y+pad)*(large.Width+pad*2)+pad)*3,large.Width*3);
        return new(large.Width+pad*2,large.Height+pad*2,output);
    }

    private static PixelImage PrepareLabelCore(PixelImage tile,int cutoff,int minimumRowPixels,
        bool preserveAntialias,int scale,int background)
    {
        int h = Math.Min(tile.Height, Math.Max(12, (int)Math.Round(tile.Height * .26)));
        var mask = new byte[tile.Width * h];
        int left = tile.Width, top = h, right = -1, bottom = -1;
        for (int y = 1; y < h; y++)
            for (int x = 1; x < tile.Width; x++)
            {
                int i = (y * tile.Width + x) * 3;
                int spread = Math.Max(tile.Rgb[i], Math.Max(tile.Rgb[i + 1], tile.Rgb[i + 2]))
                    - Math.Min(tile.Rgb[i], Math.Min(tile.Rgb[i + 1], tile.Rgb[i + 2]));
                if (tile.Luma(x, y) <= cutoff || spread > 45) continue;
                mask[y * tile.Width + x] = 255;
                left = Math.Min(left, x); right = Math.Max(right, x);
                top = Math.Min(top, y); bottom = Math.Max(bottom, y);
            }
        // Keep the strongest contiguous text band. Bullet-tip highlights below
        // it must not enlarge the glyph crop or become part of the OCR word.
        int bestStart = -1, bestEnd = -1, bestCount = 0, bandStart = -1, count = 0;
        for (int y = 0; y <= h; y++)
        {
            int rowCount = y < h ? Enumerable.Range(0, tile.Width).Count(x => mask[y * tile.Width + x] != 0) : 0;
            // Two narrow P stems contain only two lit pixels in a real PP
            // title row. Retain that row instead of truncating both letters.
            bool occupied = rowCount >= minimumRowPixels && rowCount < tile.Width * .85;
            if (occupied) { if (bandStart < 0) bandStart = y; count += rowCount; }
            else if (bandStart >= 0)
            {
                if (y - bandStart >= 3 && count > bestCount) { bestStart = bandStart; bestEnd = y - 1; bestCount = count; }
                bandStart = -1; count = 0;
            }
        }
        left = tile.Width; right = -1; top = bestStart; bottom = bestEnd;
        if (bestStart < 0) return new(1, 1, [255, 255, 255]);
        for (int y = top; y <= bottom; y++)
            for (int x = 1; x < tile.Width; x++)
                if (mask[y * tile.Width + x] != 0) { left = Math.Min(left, x); right = Math.Max(right, x); }
        if (right < left) return new(1, 1, [255, 255, 255]);
        int w = right - left + 1, height = bottom - top + 1;
        var rgb = new byte[w * height * 3];
        for (int y = 0; y < height; y++)
            for (int x = 0; x < w; x++)
            {
                byte value=(byte)(255-mask[(y+top)*tile.Width+x+left]);
                if(preserveAntialias)
                {
                    int i=((y+top)*tile.Width+x+left)*3;
                    int spread=Math.Max(tile.Rgb[i],Math.Max(tile.Rgb[i+1],tile.Rgb[i+2]))
                        -Math.Min(tile.Rgb[i],Math.Min(tile.Rgb[i+1],tile.Rgb[i+2]));
                    double intensity=Math.Clamp((tile.Luma(x+left,y+top)-background)/(220d-background),0,1);
                    value=spread<=45?(byte)Math.Round(255*(1-intensity)):(byte)255;
                }
                for(int c=0;c<3;c++) rgb[(y*w+x)*3+c]=value;
            }
        var scaled = new PixelImage(w, height, rgb).Resize(w * scale, height * scale);
        const int padding = 24;
        int ow = scaled.Width + padding * 2, oh = scaled.Height + padding * 2;
        var output = Enumerable.Repeat((byte)255, ow * oh * 3).ToArray();
        for (int y = 0; y < scaled.Height; y++)
            Array.Copy(scaled.Rgb, y * scaled.Width * 3, output, ((y + padding) * ow + padding) * 3, scaled.Width * 3);
        return new(ow, oh, output);
    }
}
