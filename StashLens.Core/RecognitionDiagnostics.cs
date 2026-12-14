using System.Globalization;
using System.Text.Json;

namespace StashLens.Recognition;

/// <summary>Save evidence from a completed scan, without storing screenshots.</summary>
public static class RecognitionDiagnostics
{
    private static readonly JsonSerializerOptions Compact = new(HybridRecognizer.JsonOptions) { WriteIndented=false };

    public static string Describe(SlotResult result)
    {
        string body=result.BodyEvidence is { } evidence
            ? FormattableString.Invariant($"; Source body candidate={evidence.Code}/{evidence.Calibre}; correlation={evidence.Score:F4}; calibre margin={evidence.Margin:F4}; complete alternatives={evidence.CompleteCalibreCoverage}; near-exact body={evidence.NearExactBody}")
            : "";
        return result.Reason+body+"; "+string.Join(" | ",result.Readings.Select(o=>
            $"{o.Pass}:{o.Text}({o.Confidence.ToString("F3",CultureInfo.InvariantCulture)})"));
    }

    public static bool TrySave(string directory,IReadOnlyList<SlotResult> results,int cutoff,string version,string fingerprint)
    {
        var temporary=new List<string>();
        try
        {
            Directory.CreateDirectory(directory);
            string Stage(string name)
            {
                string file=Path.Combine(directory,name+"."+Guid.NewGuid().ToString("N")+".tmp");
                temporary.Add(file);return file;
            }
            string json=Stage("last-recognition.json"),text=Stage("last-ocr-diagnostics.txt");
            using(var stream=File.Create(json)) JsonSerializer.Serialize(stream,results,Compact);
            var header=new[]{
                $"UTC={DateTimeOffset.UtcNow:O}; Version={version}; Pen => {cutoff}; Model={fingerprint}",
                $"Slots={results.Count}, Keep={results.Count(r=>r.Decision==StashLens.Models.AmmoDecision.Keep)}, Sell={results.Count(r=>r.Decision==StashLens.Models.AmmoDecision.Sell)}, Unknown={results.Count(r=>r.Decision==StashLens.Models.AmmoDecision.Unknown)}",
                "Completed scan evidence; no screenshot stored."
            };
            File.WriteAllLines(text,header.Concat(results.Select(r=>
                $"[{r.Bounds.X},{r.Bounds.Y}] {r.Decision}: {r.Code??"?"} {r.Calibre??"?"}; "+Describe(r))));
            File.Move(json,Path.Combine(directory,"last-recognition.json"),true);
            File.Move(text,Path.Combine(directory,"last-ocr-diagnostics.txt"),true);
            return true;
        }
        catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)) { return false; }
        finally
        {
            foreach(string path in temporary)
                try { File.Delete(path); }
                catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)) { }
        }
    }
}
