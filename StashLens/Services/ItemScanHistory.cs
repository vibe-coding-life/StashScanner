using System.Drawing;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace StashLens.Services;

internal static class ItemScanHistory
{
    internal const long MaximumScreenshotBytes=24L*1024*1024;
    internal static string Root=>Path.Combine(App.DataFolder,"diagnostics","item-scans");
    private static readonly Regex FolderName=new("^scan-[0-9]{8}T[0-9]{9}-[a-f0-9]{8}$",RegexOptions.CultureInvariant);
    internal static DirectoryInfo[] Folders()=>Directory.Exists(Root)?new DirectoryInfo(Root).EnumerateDirectories().Where(d=>FolderName.IsMatch(d.Name)).OrderByDescending(d=>d.Name,StringComparer.Ordinal).ToArray():[];
    internal static void Save(Bitmap image,string json)
    {
        string name="scan-"+DateTime.UtcNow.ToString("yyyyMMdd'T'HHmmssfff",System.Globalization.CultureInfo.InvariantCulture)+"-"+Guid.NewGuid().ToString("N")[..8];
        string folder=Path.Combine(Root,name);Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"recognition.json"),json);
        string temporary=Path.Combine(folder,"capture.tmp");image.Save(temporary,System.Drawing.Imaging.ImageFormat.Png);
        File.Move(temporary,Path.Combine(folder,"captured-screen.png"));
        var folders=Folders();foreach(var old in folders.Skip(40))old.Delete(true);
        long total=0;int index=0;
        foreach(var current in folders.Take(40))
        {
            string png=Path.Combine(current.FullName,"captured-screen.png");if(!File.Exists(png))continue;
            long bytes=new FileInfo(png).Length;
            if(index++>0&&total+bytes>MaximumScreenshotBytes)File.Delete(png);else total+=bytes;
        }
    }
    internal static object Measure(Bitmap bitmap)
    {
        var pixels=BitmapPixels.Read(bitmap);long dark=0,sum=0;int samples=0;var colours=new HashSet<int>();
        for(int y=0;y<pixels.Height;y+=8)for(int x=0;x<pixels.Width;x+=8)
        {
            int p=(y*pixels.Width+x)*3,r=pixels.Rgb[p],g=pixels.Rgb[p+1],b=pixels.Rgb[p+2];
            if(Math.Max(r,Math.Max(g,b))<8)dark++;sum+=r+g+b;samples++;colours.Add((r<<16)|(g<<8)|b);
        }
        return new {bitmap.Width,bitmap.Height,PixelFormat=bitmap.PixelFormat.ToString(),PixelSha256=Convert.ToHexString(SHA256.HashData(pixels.Rgb)),
            SampledBlackFraction=dark/(double)Math.Max(1,samples),SampledMeanChannelValue=sum/(3d*Math.Max(1,samples)),SampledDistinctColours=colours.Count};
    }
    internal static void Prune()
    {
        long screenshots=0;int index=0;
        foreach(var folder in Folders())
        {
            if(index++>=40){folder.Delete(true);continue;}
            var png=new FileInfo(Path.Combine(folder.FullName,"captured-screen.png"));
            if(!png.Exists)continue;
            if(screenshots+png.Length>MaximumScreenshotBytes&&index>1)png.Delete();else screenshots+=png.Length;
        }
    }
}
