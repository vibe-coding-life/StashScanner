using System.Text.Json;

namespace StashLens.Recognition;

/// <summary>Keep the confirmed offer and three deferrals for the running version.</summary>
public sealed class AppUpdateState
{
    public const int MaximumSkips = 3;
    private readonly string _directory;
    private readonly string _version;
    private string OfferFile => Path.Combine(_directory, "offer.json");

    public AppUpdateState(string dataFolder, string version)
    {
        AppUpdates.CompareVersions(version, "0.0.0");
        _version = version;
        _directory = Path.Combine(dataFolder, "updates", "offers", version);
    }

    public int SkipsRemaining => Enumerable.Range(1, MaximumSkips).Count(i => !File.Exists(SkipFile(i)));

    public bool TrySkip()
    {
        Directory.CreateDirectory(_directory);
        for (int index = 1; index <= MaximumSkips; index++)
        {
            string path = SkipFile(index);
            try
            {
                using var reservation = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
                return true;
            }
            catch (IOException) when (File.Exists(path)) { }
        }
        return false;
    }

    public AppRelease? LoadOffer()
    {
        try
        {
            if (!File.Exists(OfferFile) || new FileInfo(OfferFile).Length > 65536) return null;
            var release = AppUpdates.Parse(File.ReadAllText(OfferFile), _version);
            return AppUpdates.ValidateWebsiteRelease(release, _version);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void RememberOffer(AppRelease? release)
    {
        if (release is null)
        {
            if (File.Exists(OfferFile)) File.Delete(OfferFile);
            return;
        }
        AppUpdates.ValidateWebsiteRelease(release, _version);
        Directory.CreateDirectory(_directory);
        string temporary = OfferFile + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(release));
            File.Move(temporary, OfferFile, true);
        }
        finally { File.Delete(temporary); }
    }

    private string SkipFile(int index) => Path.Combine(_directory, $"skip-{index}");
}
