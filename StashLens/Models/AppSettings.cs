using System.Text.Json;
using System.Text.Json.Serialization;
using StashLens.Recognition;

namespace StashLens.Models;

public enum ItemOverlayAnimation { Smooth, Fade, None }

public sealed class AppSettings
{
    public string Hotkey { get; set; } = "F10";
    public string ItemLookupHotkey { get; set; } = "F8";
    public bool ItemInspectionMode { get; set; }
    public bool AutoItemLookup {get;set;}=true;
    public int ItemDetectionMode {get;set;}
    public int ItemOverlayMode {get;set;}
    private double _itemPriceSeconds=2;
    public double ItemPriceSeconds {get=>_itemPriceSeconds;set=>_itemPriceSeconds=double.IsFinite(value)?Math.Clamp(value,.5,30):2;}
    public string ItemImageFolder {get;set;}="";
    public bool DetailedItemDiagnostics {get;set;}=true;
    public bool AutoHoverScan {get;set;}
    public bool AutoInspectionScan {get;set;}=true;
    public bool ScanRotatedItemIcons {get;set;}=true;
    public bool CacheItemTemplates {get;set;}=true;
    public bool ItemClickRequiresShift {get;set;}=true;
    public int ItemInputProfile {get;set;}
    public int ItemHomeMode {get;set;}
    public bool KappaPve {get;set;}
    public bool KappaHoverSound {get;set;} = true;
    public bool KappaOverlayShortcut { get; set; }
    public int? KappaOverlayX { get; set; }
    public int? KappaOverlayY { get; set; }
    public double CursorPriceOpacity {get;set;}=1;
    public double PinnedPriceOpacity {get;set;}=1;
    public double ItemOverlayBackdrop {get;set;}
    public double ItemOverlayTextSize {get;set;}=14;
    private ItemValueThresholds _valueThresholds = ItemValueThresholds.Default;
    public ItemValueThresholds ValueThresholds
    {
        get => _valueThresholds;
        set => _valueThresholds = value is { IsValid: true } ? value : ItemValueThresholds.Default;
    }
    private ItemOverlayAnimation _itemOverlayMotion;
    public ItemOverlayAnimation ItemOverlayMotion
    {
        get => _itemOverlayMotion;
        set => _itemOverlayMotion = Enum.IsDefined(value) ? value : ItemOverlayAnimation.Smooth;
    }
    public bool ItemPanelLocked {get;set;}
    public int? ItemPanelX {get;set;}
    public int? ItemPanelY {get;set;}
    public bool TraderWatchPopups {get;set;}=true;
    public bool TraderWatchSound {get;set;}
    public bool TraderWatchGameOnly {get;set;}
    public const int DefaultTraderPopupSeconds = 4;
    public const int MinTraderPopupSeconds = 1;
    public const int MaxTraderPopupSeconds = 30;
    public const double DefaultTraderVolume = .5;
    private int _traderPopupSeconds = DefaultTraderPopupSeconds;
    private double _traderWatchVolume = DefaultTraderVolume;
    public int TraderPopupSeconds
    {
        get => _traderPopupSeconds;
        set => _traderPopupSeconds = Math.Clamp(value, MinTraderPopupSeconds, MaxTraderPopupSeconds);
    }
    public double TraderWatchVolume
    {
        get => _traderWatchVolume;
        set => _traderWatchVolume = double.IsFinite(value) ? Math.Clamp(value, 0, 1) : DefaultTraderVolume;
    }
    private List<TraderCountdown> _traderWatches=new();
    public List<TraderCountdown> TraderWatches {get=>_traderWatches;set=>_traderWatches=TraderWatch.Copy(value);}
    public ScanTarget ScanTarget { get; set; }
    private int _minimumPenetration = 34;
    private bool _hasInclusivePenetration;
    /// <summary>KEEP includes rounds at this penetration, as well as those above it.</summary>
    public int MinimumPenetration
    {
        get => _minimumPenetration;
        set { _minimumPenetration = value; _hasInclusivePenetration = true; }
    }

    // Preserve callers compiled against older source while changing the stored
    // setting to its inclusive name. The numeric cutoff never changes in migration.
    [JsonIgnore]
    public int MinimumPenetrationExclusive
    {
        get => MinimumPenetration;
        set => MinimumPenetration = value;
    }

    // Read old settings, but emit only MinimumPenetration. When both keys exist,
    // the explicit inclusive value takes precedence regardless of JSON order.
    [JsonPropertyName("MinimumPenetrationExclusive")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? LegacyMinimumPenetrationExclusive
    {
        get => null;
        set { if (!_hasInclusivePenetration && value is int cutoff) _minimumPenetration = cutoff; }
    }
    public int CellSize { get; set; } = 63;
    public double MinimumOcrConfidence { get; set; } = 0.68;
    public bool ShowSellHighlights { get; set; } = false;
    public bool ShowPrices { get; set; } = true;
    public bool ShowArmorRatings { get; set; }
    private int _targetArmorClass=4;
    public int TargetArmorClass { get=>_targetArmorClass;set=>_targetArmorClass=Math.Clamp(value,1,6); }
    public List<ScanRegion> Regions { get; set; } = new();
    private List<AmmoPreference> _ammoPreferences = new();
    public List<AmmoPreference> AmmoPreferences
    {
        get => _ammoPreferences;
        set => _ammoPreferences = AmmoPreferenceRules.Copy(value);
    }

    public AppSettings Snapshot() => new()
    {
        Hotkey = Hotkey, ScanTarget = ScanTarget, MinimumPenetration = MinimumPenetration,
        ItemLookupHotkey=ItemLookupHotkey,ItemInspectionMode=ItemInspectionMode,
        AutoItemLookup=AutoItemLookup,ItemDetectionMode=ItemDetectionMode,ItemOverlayMode=ItemOverlayMode,ItemPriceSeconds=ItemPriceSeconds,
        ItemImageFolder=ItemImageFolder,DetailedItemDiagnostics=DetailedItemDiagnostics,AutoHoverScan=AutoHoverScan,AutoInspectionScan=AutoInspectionScan,ScanRotatedItemIcons=ScanRotatedItemIcons,CacheItemTemplates=CacheItemTemplates,ItemClickRequiresShift=ItemClickRequiresShift,ItemInputProfile=ItemInputProfile,ItemHomeMode=ItemHomeMode,CursorPriceOpacity=CursorPriceOpacity,PinnedPriceOpacity=PinnedPriceOpacity,ItemOverlayBackdrop=ItemOverlayBackdrop,ItemOverlayTextSize=ItemOverlayTextSize,
        ItemOverlayMotion=ItemOverlayMotion,ValueThresholds=ValueThresholds,ItemPanelLocked=ItemPanelLocked,ItemPanelX=ItemPanelX,ItemPanelY=ItemPanelY,
        TraderWatchPopups=TraderWatchPopups,TraderWatchSound=TraderWatchSound,TraderWatchGameOnly=TraderWatchGameOnly,TraderWatches=TraderWatch.Copy(TraderWatches),
        TraderPopupSeconds=TraderPopupSeconds,TraderWatchVolume=TraderWatchVolume,KappaPve=KappaPve,KappaHoverSound=KappaHoverSound,
        KappaOverlayShortcut=KappaOverlayShortcut,KappaOverlayX=KappaOverlayX,KappaOverlayY=KappaOverlayY,
        CellSize = CellSize, MinimumOcrConfidence = MinimumOcrConfidence,
        ShowSellHighlights = ShowSellHighlights,
        ShowPrices = ShowPrices,
        ShowArmorRatings=ShowArmorRatings,TargetArmorClass=TargetArmorClass,
        AmmoPreferences = AmmoPreferenceRules.Copy(AmmoPreferences),
        Regions = Regions.Select(r => new ScanRegion { MonitorDevice = r.MonitorDevice,
            X = r.X, Y = r.Y, Width = r.Width, Height = r.Height }).ToList()
    };

    public static string SettingsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StashLens", "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsFile))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile)) ?? new();
        }
        catch (Exception) { /* Recover gracefully from old or broken settings. */ }
        return new();
    }

    public void Save()
    {
        string path = SettingsFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}

public sealed class ScanRegion
{
    public string MonitorDevice { get; set; } = "";
    public int X { get; set; }
    public int Y { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
}
