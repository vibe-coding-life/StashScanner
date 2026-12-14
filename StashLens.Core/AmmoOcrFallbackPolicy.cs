using System.Text.RegularExpressions;
using StashLens.Models;
namespace StashLens.Recognition;

public static class AmmoOcrFallbackPolicy
{
    public static bool NeedsRetry(OcrReading first,IReadOnlySet<string> known)=>first.Confidence<.90||!known.Contains(AmmoCatalog.Normalize(first.Text));
    public static bool UseRetry(OcrReading first,OcrReading retry,IReadOnlySet<string> known,double minimum)
    {
        string a=AmmoCatalog.Normalize(first.Text),b=AmmoCatalog.Normalize(retry.Text);
        if(string.IsNullOrWhiteSpace(b)||retry.Confidence<0||retry.Confidence>1)return false;
        if(first.Confidence>=minimum&&a!=b)
        {
            if(known.Contains(a))return false;
            string digits=Regex.Replace(a,"[^0-9]","");
            if(digits.Length>0&&digits!=Regex.Replace(b,"[^0-9]",""))return false;
            if(a.StartsWith(b,StringComparison.Ordinal)&&a.Length>b.Length)return false;
        }
        return retry.Confidence>first.Confidence||!known.Contains(a)&&known.Contains(b)&&retry.Confidence>=minimum;
    }
}
