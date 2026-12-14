using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using StashLens.Models;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;
public partial class MainWindow
{
    private async Task CheckCurrentUserFramesAsync(string directory,Action<bool,string> require)
    {
        string fixture=Path.Combine(Environment.CurrentDirectory,"tests/fixtures/current-ammo");
        using var expected=JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture,"expected.json")));
        string temporary=Path.Combine(Path.GetTempPath(),"stashlens-ammo-replay-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temporary);
        try
        {
            using(var archive=ZipFile.OpenRead(Path.Combine(fixture,"reference-cache-2026-11-18.zip")))
                foreach(string name in new[]{"ammo","icons","masked"})
                {
                    using var input=archive.GetEntry(name+".json")!.Open();
                    using var output=File.Create(Path.Combine(temporary,name+".json"));input.CopyTo(output);
                }
            var snapshot=AmmoMetadataService.LoadCache(Path.Combine(temporary,"ammo.json"));
            var model=BuildRecognitionModel(snapshot,ReferenceBootstrap.LoadCache(Path.Combine(temporary,"icons.json"),snapshot.VisualItems),
                MaskedReferenceBootstrap.LoadCache(Path.Combine(temporary,"masked.json"),snapshot.VisualItems));
            System.Drawing.Rectangle Bounds(JsonElement row)=>new(row.GetProperty("X").GetInt32(),row.GetProperty("Y").GetInt32(),row.GetProperty("Width").GetInt32(),row.GetProperty("Height").GetInt32());
            string frame=Path.Combine(fixture,"ammo-user-2026-11-18.png");
            require(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(frame)))=="f6000be250e38b64d044ff619dffb4639fc62275661114ab11034665b772c0de","Actual support ammo PNG remains byte-identical");
            using var image=Capture.FromFile(frame);
            var watch=System.Diagnostics.Stopwatch.StartNew();
            var summary=await Task.Run(()=>model.Scanner.ScanCells(image.Image,expected.RootElement.GetProperty("AllBounds").EnumerateArray().Select(Bounds).ToArray(),
                new AppSettings {MinimumPenetration=30,MinimumOcrConfidence=.68,ShowSellHighlights=true},CancellationToken.None));
            File.WriteAllText(Path.Combine(directory,"current-user-ammo-replay.json"),JsonSerializer.Serialize(new {Scope="Exact original user support frame and original uploaded caches, production scanner. Dated identity facts; not unseen-image accuracy.",Milliseconds=watch.ElapsedMilliseconds,Summary=summary},HybridRecognizer.JsonOptions));
            var failures=new List<string>();
            foreach(var row in expected.RootElement.GetProperty("Expected").EnumerateArray())
            {
                var bounds=Bounds(row.GetProperty("Bounds"));var result=summary.Results!.Single(r=>r.Bounds==bounds);
                bool ok=result.Code==row.GetProperty("Code").GetString()&&result.Calibre==row.GetProperty("Calibre").GetString()
                    &&result.Penetration==row.GetProperty("Penetration").GetInt32()&&(int)result.Decision==row.GetProperty("Decision").GetInt32();
                if(!ok)failures.Add($"Actual user ammo [{bounds.X},{bounds.Y}]: "+JsonSerializer.Serialize(result));
            }
            string traderFrame=Path.Combine(fixture,"trader-user-2026-11-18.png");
            require(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(traderFrame)))=="3eb1566b0e550e42eaf1c2810af90596c95fae7c1dff273aa9705204c19c8e09","Actual support trader PNG remains byte-identical");
            using var traders=Capture.FromFile(traderFrame);var captured=expected.RootElement.GetProperty("TraderCapturedAt").GetDateTimeOffset();
            var read=await Task.Run(()=>TraderScreenReader.Read(traders.Image,captured,CancellationToken.None));
            File.WriteAllText(Path.Combine(directory,"current-user-trader-replay.json"),JsonSerializer.Serialize(read,HybridRecognizer.JsonOptions));
            foreach(string failure in failures)Console.Error.WriteLine(failure);
            require(failures.Count==0,"All93 actual user ammo identities/statistics/colours agree; "+string.Join("\n",failures));
            foreach(var row in expected.RootElement.GetProperty("TraderTimes").EnumerateObject())
                require(read.Timers.Any(t=>t.TraderName==row.Name&&TraderWatch.Format(t.ResetsAt-captured)==row.Value.GetString()),"Actual user trader pixels return exact countdown: "+row.Name);
        }
        finally{Directory.Delete(temporary,true);}
    }
}
