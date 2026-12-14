namespace StashLens.Recognition;

/// <summary>Generic contrast stretch of observed tooltip pixels, without character proposals.</summary>
public static class TooltipTextPixels
{
    public static PixelImage Stretch(PixelImage source)
    {
        var histogram=new int[256];
        for(int y=0;y<source.Height;y++)for(int x=0;x<source.Width;x++)histogram[source.Luma(x,y)]++;
        int count=source.Width*source.Height;
        int Quantile(double fraction){int sum=0;for(int i=0;i<256;i++){sum+=histogram[i];if(sum>=Math.Max(1,count*fraction))return i;}return 255;}
        int low=Quantile(.05),high=Quantile(.98);if(high-low<12)return source;
        var rgb=new byte[source.Rgb.Length];
        for(int y=0;y<source.Height;y++)for(int x=0;x<source.Width;x++)
        {byte value=(byte)Math.Clamp((source.Luma(x,y)-low)*255/(high-low),0,255);int p=(y*source.Width+x)*3;rgb[p]=rgb[p+1]=rgb[p+2]=value;}
        return new(source.Width,source.Height,rgb);
    }
}
