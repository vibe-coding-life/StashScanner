using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public static class MarketDiagnosticHistory
{
    public const int Limit=10;
    public static void Save(string folder,string json,DateTimeOffset? time=null)
    {
        Directory.CreateDirectory(folder);
        string latest=Path.Combine(folder,"last-market-recognition.json");
        File.WriteAllText(latest+".tmp",json);File.Move(latest+".tmp",latest,true);
        string history=Path.Combine(folder,"market-history");Directory.CreateDirectory(history);
        string name="market-"+(time??DateTimeOffset.UtcNow).UtcDateTime.ToString("yyyyMMdd'T'HHmmssfff'Z'")
            +"-"+Guid.NewGuid().ToString("N")[..8]+".json";
        File.WriteAllText(Path.Combine(history,name),json);
        foreach(string old in Directory.EnumerateFiles(history,"*.json")
            .Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^market-[0-9]{8}T[0-9]{9}Z-[a-f0-9]{8}\.json$"))
            .OrderByDescending(Path.GetFileName,StringComparer.Ordinal).Skip(Limit)) File.Delete(old);
    }
}
