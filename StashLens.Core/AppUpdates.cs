using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StashLens.Recognition;

public sealed record AppRelease(string Version,string Url,string Sha256,long Bytes);
public sealed record InstalledRelease(string Version,string Directory,string ExeSha256,string PackageSha256);

/// <summary>HTTPS feed, bounded verified ZIPs, immutable per-user installs. Never replaces a running executable.</summary>
public static class AppUpdates
{
    public const string ExecutableFileName = "StashScanner.exe";
    public const string WebsiteFeedUrl = "https://stashscanner.com/updates/windows-x64.json";
    private const string LegacyExecutableFileName = "StashLens.exe";
    public const long MaximumBytes=256L*1024*1024;
    public static int CompareVersions(string first,string second)
    {
        int[] Parts(string value)
        {
            var m=Regex.Match(value??"",@"^(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:-preview\.(0|[1-9][0-9]{0,8}))?$");
            if(!m.Success) throw new InvalidDataException("Unsupported update version");
            return [int.Parse(m.Groups[1].Value),int.Parse(m.Groups[2].Value),int.Parse(m.Groups[3].Value),m.Groups[4].Success?int.Parse(m.Groups[4].Value):int.MaxValue];
        }
        var a=Parts(first);var b=Parts(second);
        for(int i=0;i<a.Length;i++) if(a[i]!=b[i]) return a[i].CompareTo(b[i]);
        return 0;
    }
    private static Uri Https(string url)
    {
        if(!Uri.TryCreate(url,UriKind.Absolute,out var uri)||uri.Scheme!="https"||uri.UserInfo.Length>0||uri.Fragment.Length>0)
            throw new InvalidDataException("Updates require an absolute HTTPS URL without embedded credentials");
        return uri;
    }
    public static AppRelease Parse(string json,string current)
    {
        var release=JsonSerializer.Deserialize<AppRelease>(json)??throw new InvalidDataException("Empty update manifest");
        CompareVersions(release.Version,current);Https(release.Url);
        if(release.Sha256 is null||!Regex.IsMatch(release.Sha256,"^[a-fA-F0-9]{64}$")||release.Bytes<1||release.Bytes>MaximumBytes)
            throw new InvalidDataException("Invalid update size or SHA256");
        return release;
    }

    public static string WebsitePackageUrl(string version)
    {
        CompareVersions(version, "0.0.0");
        return "https://stashscanner.com/downloads/StashScanner-Windows-x64.zip?v=" + version;
    }

    public static AppRelease ValidateWebsiteRelease(AppRelease release, string current)
    {
        Parse(JsonSerializer.Serialize(release), current);
        if (CompareVersions(release.Version, current) <= 0 || release.Url != WebsitePackageUrl(release.Version))
            throw new InvalidDataException("The release must be newer and use the StashScanner download.");
        return release;
    }

    public static async Task<AppRelease?> CheckWebsiteAsync(HttpClient client, string current, CancellationToken token)
    {
        var release = await CheckAsync(client, WebsiteFeedUrl, current, token).ConfigureAwait(false);
        return release is null ? null : ValidateWebsiteRelease(release, current);
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, string url, CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, Https(url));
        request.Headers.CacheControl = new() { NoCache = true };
        return await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
    }

    public static async Task<AppRelease?> CheckAsync(HttpClient client,string feed,string current,CancellationToken token)
    {
        using var response=await GetAsync(client,feed,token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();Https(response.RequestMessage?.RequestUri?.AbsoluteUri??feed);
        await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var memory=new MemoryStream();var buffer=new byte[8192];int count;
        while((count=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
        {if(memory.Length+count>65536) throw new InvalidDataException("Update manifest is too large");memory.Write(buffer,0,count);}
        var release=Parse(System.Text.Encoding.UTF8.GetString(memory.ToArray()),current);
        return CompareVersions(release.Version,current)>0?release:null;
    }
    public static async Task<InstalledRelease> DownloadAsync(HttpClient client,AppRelease release,string dataFolder,
        string current,CancellationToken token,IProgress<double>? progress=null)
    {
        Parse(JsonSerializer.Serialize(release),current);
        if(CompareVersions(release.Version,current)<=0) throw new InvalidDataException("Update is not newer");
        string root=Path.Combine(dataFolder,"updates");Directory.CreateDirectory(root);
        string name=release.Version+"-"+Guid.NewGuid().ToString("N");string target=Path.Combine(root,name);string download=target+".zip";
        try
        {
            using var response=await GetAsync(client,release.Url,token).ConfigureAwait(false);
            response.EnsureSuccessStatusCode();Https(response.RequestMessage?.RequestUri?.AbsoluteUri??release.Url);
            if(response.Content.Headers.ContentLength is long declared&&declared!=release.Bytes) throw new InvalidDataException("Update length differs from manifest");
            await using(var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false))
            await using(var file=new FileStream(download,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true))
            {
                var buffer=new byte[81920];long total=0;int count;
                while((count=await input.ReadAsync(buffer,token).ConfigureAwait(false))>0)
                {
                    total+=count;if(total>release.Bytes) throw new InvalidDataException("Update exceeds declared size");
                    await file.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);progress?.Report(total*100d/release.Bytes);
                }
                if(total!=release.Bytes) throw new InvalidDataException("Update download is incomplete");
            }
            await using(var file=File.OpenRead(download))
                if(!Convert.ToHexString(await SHA256.HashDataAsync(file,token).ConfigureAwait(false)).Equals(release.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Update SHA256 verification failed");
            Extract(download,target,token);
            string exe=FindExecutable(target);
            return new(release.Version,name,Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(exe))),release.Sha256);
        }
        catch {if(Directory.Exists(target)) Directory.Delete(target,true);throw;}
        finally {if(File.Exists(download)) File.Delete(download);}
    }
    public static void Extract(string archive,string target,CancellationToken token=default)
    {
        if(Directory.Exists(target)) throw new IOException("Update destination already exists");
        using var zip=ZipFile.OpenRead(archive);var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);long bytes=0;
        if(zip.Entries.Count>5000) throw new InvalidDataException("Too many update entries");
        foreach(var entry in zip.Entries)
        {
            token.ThrowIfCancellationRequested();string name=entry.FullName.Replace('\\','/');
            var segments=name.TrimEnd('/').Split('/');
            if(name.StartsWith('/')||segments.Any(s=>s.Length==0||s is "." or ".."||s.Contains(':')||s.EndsWith('.')||s.EndsWith(' ')
                ||Regex.IsMatch(s,@"^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(?:\.|$)",RegexOptions.IgnoreCase))
                ||!seen.Add(name.TrimEnd('/'))||((entry.ExternalAttributes>>16)&0xF000)==0xA000||(entry.ExternalAttributes&0x400)!=0)
                throw new InvalidDataException("Unsafe or duplicate update path");
            bytes=checked(bytes+entry.Length);
            if(bytes>512L*1024*1024||entry.Length>128L*1024*1024) throw new InvalidDataException("Expanded update is too large");
        }
        if (seen.Contains(ExecutableFileName) == seen.Contains(LegacyExecutableFileName))
            throw new InvalidDataException("Update must contain one app executable");
        foreach(string required in new[]{"Assets/library.zip","tessdata/eng.traineddata"})
            if(!seen.Contains(required)) throw new InvalidDataException("Update is missing "+required);
        Directory.CreateDirectory(target);
        try
        {
            foreach(var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();string name=entry.FullName.Replace('\\','/');string destination=Path.GetFullPath(Path.Combine(target,name));
                if(!destination.StartsWith(Path.GetFullPath(target)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsafe update destination");
                if(name.EndsWith('/')) Directory.CreateDirectory(destination);
                else {Directory.CreateDirectory(Path.GetDirectoryName(destination)!);entry.ExtractToFile(destination);}
            }
            using var exe=File.OpenRead(FindExecutable(target));
            if(exe.ReadByte()!='M'||exe.ReadByte()!='Z') throw new InvalidDataException("Update does not contain a Windows executable");
        }
        catch {Directory.Delete(target,true);throw;}
    }
    public static string Executable(string dataFolder,InstalledRelease release)
    {
        CompareVersions(release.Version,"0.0.0");
        if(release.Directory is null||!Regex.IsMatch(release.Directory,"^"+Regex.Escape(release.Version)+"-[a-f0-9]{32}$")) throw new InvalidDataException("Invalid installed update path");
        string path=FindExecutable(Path.Combine(dataFolder,"updates",release.Directory));
        if(!Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).Equals(release.ExeSha256,StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Installed executable changed or is missing");
        return path;
    }
    private static string FindExecutable(string directory)
    {
        string current = Path.Combine(directory, ExecutableFileName);
        if (File.Exists(current)) return current;
        string legacy = Path.Combine(directory, LegacyExecutableFileName);
        if (File.Exists(legacy)) return legacy;
        throw new InvalidDataException("Installed executable is missing");
    }
    public static void Activate(string dataFolder,InstalledRelease release)
    {
        Executable(dataFolder,release);string path=Path.Combine(dataFolder,"updates","active.json");
        File.WriteAllText(path+".tmp",JsonSerializer.Serialize(release));File.Move(path+".tmp",path,true);
    }

    public static FileStream LockInstallation(string dataFolder)
    {
        string root = Path.Combine(dataFolder, "updates");
        Directory.CreateDirectory(root);
        return new FileStream(Path.Combine(root, "install.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
    public static async Task PreflightAsync(string dataFolder,InstalledRelease release,CancellationToken token)
    {
        string exe=Executable(dataFolder,release);
        VerifyBinaryVersion(exe,release.Version);
        using var check=Process.Start(new ProcessStartInfo(exe,"--startup-check")
            {UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)!})??throw new IOException("Could not start the update check");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try {await check.WaitForExitAsync(timeout.Token).ConfigureAwait(false);}
        catch {if(!check.HasExited)check.Kill(true);throw;}
        if(check.ExitCode!=0)throw new IOException("Downloaded app failed its startup check. Current version retained.");
    }
    private static void VerifyBinaryVersion(string exe,string expected)
    {
        string? actual=FileVersionInfo.GetVersionInfo(exe).ProductVersion?.Split('+')[0];
        if(actual!=expected)throw new InvalidDataException("Downloaded executable version does not match its update manifest");
    }
    // Old shortcuts hand off to a validated newer per-user install, without overwriting the old folder.
    public static bool TryRunActive(string dataFolder,string current)
    {
        string marker=Path.Combine(dataFolder,"updates","active.json");
        try
        {
            if(!File.Exists(marker)) return false;
            var release=JsonSerializer.Deserialize<InstalledRelease>(File.ReadAllText(marker));
            if(release is null||CompareVersions(release.Version,current)<=0) return false;
            string exe=Executable(dataFolder,release);VerifyBinaryVersion(exe,release.Version);
            using var process=Process.Start(new ProcessStartInfo(exe){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)!});
            if(process is null||process.WaitForExit(1500)) {File.Delete(marker);return false;}
            return true;
        }
        catch(Exception e) when(e is IOException or InvalidDataException or JsonException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or OverflowException)
        {return false;}
    }
}
