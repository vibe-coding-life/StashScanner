using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace StashLens.Services;

/// <summary>Full-resolution upstream templates in the per-user cache, not the application directory.</summary>
internal static class ItemImageData
{
    internal const string Url="https://github.com/RatScanner/RatScannerData/releases/download/20261117/Data.zip";
    internal const string Sha256="ff777706d4d563b4edb06ea1dfd222f10bd83633e333b71c4a652c56c3fc180c";
    internal const long Bytes=101612379;
    internal static string Root=>Path.Combine(App.DataFolder,"item-images-20261117");
    internal static string Icons=>Path.Combine(Root,"icons");
    internal static bool Ready=>File.Exists(Path.Combine(Root,"ready.txt"))&&File.ReadAllText(Path.Combine(Root,"ready.txt"))==Sha256&&Directory.Exists(Icons);
    internal static async Task<string> EnsureAsync(CancellationToken token,IProgress<string>? status=null)
    {
        MigratePreviousCache();
        if(Ready)return Icons;
        Directory.CreateDirectory(App.DataFolder);string archive=Path.Combine(App.DataFolder,"item-images-download.zip");
        try
        {
            status?.Report("Downloading full item images · first setup only (97 MB)…");
            using var client=new HttpClient {Timeout=TimeSpan.FromMinutes(5)};
            using var response=await client.GetAsync(Url,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);response.EnsureSuccessStatusCode();
            await using(var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using(var output=new FileStream(archive,FileMode.Create,FileAccess.Write,FileShare.None,81920,true))
            {
                var buffer=new byte[81920];long total=0;int n;
                while((n=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
                {total+=n;if(total>Bytes)throw new InvalidDataException("Item-data download exceeds published size");await output.WriteAsync(buffer.AsMemory(0,n),token).ConfigureAwait(false);status?.Report($"Downloading full item images · {total*100/Bytes}%");}
                if(total!=Bytes)throw new InvalidDataException("Item-data download is incomplete");
            }
            status?.Report("Verifying full item images…");
            await using(var file=File.OpenRead(archive))
                if(!Convert.ToHexString(await SHA256.HashDataAsync(file,token).ConfigureAwait(false)).Equals(Sha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Item-data checksum mismatch");
            return await Task.Run(()=>Install(archive,token,status),token).ConfigureAwait(false);
        }
        finally{if(File.Exists(archive))File.Delete(archive);}
    }
    internal static void MigratePreviousCache()
    {
        if (Directory.Exists(Root) || !Directory.Exists(App.DataFolder)) return;
        foreach (string previous in Directory.EnumerateDirectories(App.DataFolder, "*-20261117"))
        {
            string marker = Path.Combine(previous, "ready.txt");
            if (!File.Exists(marker) || File.ReadAllText(marker) != Sha256
                || !Directory.Exists(Path.Combine(previous, "icons"))) continue;
            Directory.Move(previous, Root);
            return;
        }
    }
    internal static string Install(string archive,CancellationToken token,IProgress<string>? status=null)
    {
        string staging=Root+"-"+Guid.NewGuid().ToString("N");Directory.CreateDirectory(Path.Combine(staging,"icons"));
        try
        {
            using var zip=ZipFile.OpenRead(archive);int count=0;long expanded=0;
            var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in zip.Entries.Where(e=>Regex.IsMatch(e.FullName,"^icons/[a-f0-9]{24}\\.png$")))
            {
                token.ThrowIfCancellationRequested();string name=entry.FullName[6..];
                if(!Regex.IsMatch(name,"^[a-f0-9]{24}\\.png$")||!seen.Add(name)||entry.Length>2*1024*1024)throw new InvalidDataException("Invalid item-image entry");
                expanded+=entry.Length;if(expanded>128*1024*1024)throw new InvalidDataException("Expanded item images are too large");
                entry.ExtractToFile(Path.Combine(staging,"icons",name));count++;if(count%100==0)status?.Report($"Preparing item images · {count:N0} / 5,408");
            }
            if(count!=5408)throw new InvalidDataException("Item image library is incomplete");
            File.WriteAllText(Path.Combine(staging,"ready.txt"),Sha256);
            if(Directory.Exists(Root))Directory.Delete(Root,true);Directory.Move(staging,Root);return Icons;
        }
        catch{if(Directory.Exists(staging))Directory.Delete(staging,true);throw;}
    }
}
