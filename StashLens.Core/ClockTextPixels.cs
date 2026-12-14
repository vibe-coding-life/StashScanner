namespace StashLens.Recognition;

public static class ClockTextPixels
{
    public static PixelImage Prepare(PixelImage pixels,int scale,bool binary)
    {
        var border=new List<int>();
        for(int x=0;x<pixels.Width;x++){border.Add(pixels.Luma(x,0));border.Add(pixels.Luma(x,pixels.Height-1));}
        for(int y=0;y<pixels.Height;y++){border.Add(pixels.Luma(0,y));border.Add(pixels.Luma(pixels.Width-1,y));}
        border.Sort();int background=border[border.Count/2];
        var resized=pixels.Resize(pixels.Width*scale,pixels.Height*scale);
        const int pad=16;int width=resized.Width+pad*2,height=resized.Height+pad*2;
        var rgb=Enumerable.Repeat((byte)255,width*height*3).ToArray();
        for(int y=0;y<resized.Height;y++)for(int x=0;x<resized.Width;x++)
        {
            int light=resized.Luma(x,y);
            double normalized=background>=128?light*255d/Math.Max(1,background):255-(light-background)*255d/Math.Max(1,235-background);
            byte value=(byte)Math.Clamp(Math.Round(normalized),0,255);if(binary)value=(byte)(value<180?0:255);
            int p=((y+pad)*width+x+pad)*3;rgb[p]=rgb[p+1]=rgb[p+2]=value;
        }
        return new(width,height,rgb);
    }
}
