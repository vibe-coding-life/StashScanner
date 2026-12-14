using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using StashLens.Models;
using StashLens.Services;
using StashLens.Recognition;
using Forms = System.Windows.Forms;

namespace StashLens;

public partial class MainWindow : Window
{
    private AppSettings _settings=AppSettings.Load();
    private readonly AmmoCatalog _starterCatalog;
    private readonly IReadOnlyList<IconReference> _starterReferences;
    private readonly IReadOnlyList<VerifiedAmmoItem> _datedVisualItems;
    private readonly AmmoLibrary? _library;
    private readonly string _assetRoot;
    private IReadOnlyList<VerifiedAmmoItem> _activeVisualItems=[];
    private AmmoCatalog _catalog;
    private AmmoScanner _scanner;
    private string _recognitionFingerprint;
    private readonly AutomaticGridDetector _detector = new();
    private OverlayWindow? _overlay;
    private OverlayMode _overlayMode = OverlayMode.Off;
    private ScanSummary? _lastScan;
    private MarketScan? _lastMarket;
    private string _marketDataDescription="Dated July 2026 PvE stats";
    private System.Drawing.Rectangle _lastBounds;
    private CancellationTokenSource? _running;
    private Forms.NotifyIcon? _tray;
    private System.Drawing.Icon? _trayIcon;
    private nint _handle;
    private bool _registered;
    private AmmoPrices _prices = AmmoPrices.Load(PriceCacheFile);
    private bool _refreshingPrices;
    private bool _refreshingAmmoData;
    private bool _closing;
    private bool _formReady;
    private bool _changingOverlay;
    private bool _restoreAfterCapture;
    private CancellationTokenSource? _scanCountdown;
    private readonly CancellationTokenSource _dataLifetime=new();
    private static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StashLens");
    private static string MetadataCacheFile => Path.Combine(DataFolder,"ammo-current.json");
    private static string ReferenceCacheFile => Path.Combine(DataFolder,"icon-current.json");
    private static string MaskedReferenceCacheFile => Path.Combine(DataFolder,"icon-masked-current.json");
    private static string ImageImportLogFile => Path.Combine(DataFolder,"last-image-import.txt");
    private static string PriceCacheFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "StashLens", "prices.json");

    public MainWindow()
    {
        InitializeComponent();
        Icon=AppBranding.LoadWindowIcon();
        Title=AppBranding.WindowTitle;
        FooterVersion.Text=AppBranding.VersionLabel;
        ValueBandLegend.Text=PriceTextView.ValueLegend(_settings.ValueThresholds);
        InitializeWindowBounds();
        _assetRoot=AssetBundle.Resolve(Path.Combine(AppContext.BaseDirectory,"Assets"),Path.Combine(DataFolder,"asset-cache"));
        _starterCatalog=new AmmoCatalog(Path.Combine(AppContext.BaseDirectory,"Assets","ammo-data.json"),
            Path.Combine(AppContext.BaseDirectory,"Assets","canonical-identities.json"));
        _starterReferences=new[] { "icon-references.json","verified-fixture-references.json" }
            .Select(file => Path.Combine(AppContext.BaseDirectory,"Assets",file))
            .Where(File.Exists)
            .SelectMany(file => JsonSerializer.Deserialize<IconReference[]>(File.ReadAllText(file),HybridRecognizer.JsonOptions) ?? [])
            .ToArray();
        _datedVisualItems=AmmoPackRegistry.LoadDatedVisualItems(Path.Combine(AppContext.BaseDirectory,"Assets","ammo-pack-data.json"));
        try { _library=AmmoLibrary.Load(Path.Combine(_assetRoot,"AmmoLibrary")); }
        catch(Exception error) when(FailureDiagnostics.IsRecoverable(error))
        { FailureDiagnostics.TryWrite(App.ErrorLogPath,"Local ammunition library",error); }
        var initial=PreferBundledSnapshot(AmmoMetadataService.LoadCache(MetadataCacheFile));
        if(initial.Items.Count>0)
        {
            var model=BuildRecognitionModel(initial,ReferenceBootstrap.LoadCache(ReferenceCacheFile,initial.VisualItems),
                MaskedReferenceBootstrap.LoadCache(MaskedReferenceCacheFile,initial.Items));
            _catalog=model.Catalog;_scanner=model.Scanner;_recognitionFingerprint=model.Fingerprint;
            _activeVisualItems=model.VisualItems!;
            AmmoDataState.Text=AmmoDataDescription(initial,model);
            _marketDataDescription=$"PvP stats snapshot {initial.RetrievedAt:yyyy-MM-dd}; refresh ammo data for updates";
        }
        else
        {
            _activeVisualItems=_datedVisualItems;_catalog=_starterCatalog;
            var cachedGrid=ReferenceBootstrap.LoadCache(ReferenceCacheFile,_datedVisualItems);
            var cachedBodies=MaskedReferenceBootstrap.LoadCache(MaskedReferenceCacheFile,_datedVisualItems.Where(i=>!i.IsPack));
            var localReferences=_starterReferences.Concat(cachedGrid).ToArray();
            _scanner=new AmmoScanner(_catalog,localReferences,cachedBodies,_datedVisualItems);
            _recognitionFingerprint=ModelFingerprint(_catalog,localReferences,cachedBodies,_datedVisualItems);
        }
        string[] options={"F6","F7","F8","F9","F10","F11","F12","1","2"};
        int selected=Array.IndexOf(options,_settings.Hotkey);
        HotkeyBox.SelectedIndex=selected>=0 ? selected : 4;
        // Keep the displayed choice, registration and help consistent if an old
        // settings file contains an unsupported key.
        _settings.Hotkey=options[HotkeyBox.SelectedIndex];
        ScanTargetBox.SelectedIndex=_settings.ScanTarget==ScanTarget.Market?1:0;
        RefreshHotkeyHelp();
        CurrentState.Text=$"Ready · {_settings.Hotkey} starts a {(_settings.ScanTarget==ScanTarget.Market?"market":"inventory")} scan";
        ThresholdBox.Text=_settings.MinimumPenetration.ToString();
        SlotSizeBox.Text=_settings.CellSize.ToString();
        ShowRedBox.IsChecked=_settings.ShowSellHighlights;
        ShowPricesBox.IsChecked=_settings.ShowPrices;
        ShowArmorRatingsBox.IsChecked=_settings.ShowArmorRatings;
        ArmorClassBox.SelectedIndex=_settings.TargetArmorClass-1;
        RefreshRegions();
        InitializeTools();InitializeTraderWatch();InitializeCollector();
        _formReady=true;
        ShowHomeMode(_settings.ItemHomeMode);
        ShowWelcomePage();
        UpdateScanAction();
    }

    private async void Window_Loaded(object sender,RoutedEventArgs e)
    {
        // Explicit offline smoke check: no global hotkey, tray or network work.
        if(System.Windows.Application.Current is App {IsStartupCheck:true}) return;
        await CheckUpdateAsync();
        if (_closing) return;
        TryRegisterHotkey();ConfigureItemAutomation();ConfigureTraderTimer();ConfigureGoonTracking();
        _trayIcon=AppBranding.LoadTrayIcon();
        _tray=new Forms.NotifyIcon
        {
            Text=$"{AppBranding.DisplayName} ammo overlay",
            Icon=_trayIcon,
            Visible=true,
            ContextMenuStrip=new Forms.ContextMenuStrip()
        };
        _tray.ContextMenuStrip.Items.Add($"Show {AppBranding.DisplayName}",null,(_,_)=>Dispatcher.Invoke(ShowSettings));
        _tray.ContextMenuStrip.Items.Add("Hide overlay",null,(_,_)=>Dispatcher.Invoke(() => { HideOverlay(); HideKappaOverlay(); }));
        _tray.ContextMenuStrip.Items.Add("Exit",null,(_,_)=>Dispatcher.Invoke(Close));
        _tray.DoubleClick+=(_,_)=>Dispatcher.Invoke(ShowSettings);
        RefreshHotkeyHelp();
        _ = RefreshAmmoDataAsync(loadCacheFirst:true);
        if (_settings.ShowPrices) _ = RefreshPricesAsync();
    }

    private nint WindowProc(nint hwnd,int msg,nint wParam,nint lParam,ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && (_updatePromptOpen || _updating)) { handled = true; return 0; }
        if (msg == Native.WM_SYSCOMMAND && (wParam.ToInt64() & 0xfff0) == Native.SC_MAXIMIZE)
        {
            handled = true;
            return 0;
        }
        if(msg==Native.WM_HOTKEY && wParam==new IntPtr(ItemHotkeyId))
        {handled=true;_ = LookupItemAsync();return IntPtr.Zero;}
        if (msg == Native.WM_HOTKEY && wParam == new IntPtr(KappaOverlayHotkeyId))
        {handled=true;ToggleKappaOverlay();return IntPtr.Zero;}
        if (msg==Native.WM_HOTKEY && wParam==new IntPtr(Native.HOTKEY_ID))
        {
            handled=true;
            if(_scanCountdown is not null) { _scanCountdown.Cancel();return IntPtr.Zero; }
            // A global shortcut does not move focus out of the threshold field.
            // Commit its displayed value before snapshotting a new scan/cycle.
            if(_running is null && !SaveHomeThreshold())
            {
                ShowHomeMode(1);
                ShowSettings();ThresholdBox.Focus();return IntPtr.Zero;
            }
            _=ToggleOverlayAsync();
        }
        return IntPtr.Zero;
    }

    private void TryRegisterHotkey()
    {
        // Release our item key first so changing the ammo key to F8 cannot conflict with our own registration.
        if(_itemRegistered){Native.UnregisterHotKey(_handle,ItemHotkeyId);_itemRegistered=false;}
        if (_registered) { Native.UnregisterHotKey(_handle,Native.HOTKEY_ID); _registered=false; }
        _registered=Native.RegisterHotKey(_handle,Native.HOTKEY_ID,(uint)Native.MOD_NOREPEAT,Native.KeyCode(_settings.Hotkey));
        if (!_registered)
            CurrentState.Text=$"Could not register {_settings.Hotkey} — another application may use it";
        else
            CurrentState.Text=$"Ready · {_settings.Hotkey} toggles the overlay";
        RegisterItemHotkey();
        RegisterKappaOverlayHotkey();
    }

    private void RefreshRegions() => RegionsText.Text=$"Automatic full-monitor scan · database: {_catalog.Count} rounds · manual fallback regions: {_settings.Regions.Count}";

    private void RefreshHotkeyHelp()
    {
        OverlayInstructions.Text=$"{_settings.Hotkey}: scan with all colours → hide highlights → scan again. Orange means identity is unconfirmed. Outlines are click-through.";
        CutoffDescription.Text=$"Keep ammo with penetration => {_settings.MinimumPenetration}";
        ScanIntroduction.Text=$"Open your inventory in Tarkov, then press {_settings.Hotkey}.";
        ScanHotkey.Text=_settings.Hotkey;
        ShortcutDescription.Text=$"Shortcut: {_settings.Hotkey}";
        RefreshTargetHelp();
        if (_tray is not null) _tray.Text=$"{AppBranding.DisplayName} · {_settings.Hotkey} scans / hides highlights";
    }

    private void UpdateScanAction()
    {
        HomeHeading.Text=_running is not null?"SCANNING…":_overlayMode==OverlayMode.Off?"READY TO SCAN":"SCAN COMPLETE";
        ScanActionLabel.Text=_changingOverlay?"UPDATING HIGHLIGHTS…":_running is not null?"CANCEL SCAN":_overlayMode switch
        {
            OverlayMode.Red=>"HIDE HIGHLIGHTS",
            OverlayMode.RedGreen=>"HIDE HIGHLIGHTS",
            OverlayMode.RedGreenOrange=>"HIDE HIGHLIGHTS",
            _=>"SCAN INVENTORY"
        };
        if(_settings.ScanTarget==ScanTarget.Market && _running is null && !_changingOverlay)
            ScanActionLabel.Text=_overlayMode==OverlayMode.Off?"SCAN MARKET OFFERS":"HIDE HIGHLIGHTS";
    }

    private void SetActivity(string stage,double? percent=null)
    {
        foreach(var bar in new[]{ScanProgressBar,SettingsProgressBar})
        {bar.Visibility=Visibility.Visible;bar.IsIndeterminate=percent is null;bar.Value=Math.Clamp(percent??0,0,100);}
        SettingsActivityText.Text=stage;SettingsActivityText.Visibility=Visibility.Visible;
    }

    private void ClearActivity()
    {
        foreach(var bar in new[]{ScanProgressBar,SettingsProgressBar})
        {bar.IsIndeterminate=false;bar.Value=0;bar.Visibility=Visibility.Collapsed;}
        SettingsActivityText.Visibility=Visibility.Collapsed;
    }

    private IProgress<ScanProgress> TrackScan(CancellationTokenSource cts)
        =>new Progress<ScanProgress>(p=>
        {
            if(_closing || cts.IsCancellationRequested || !ReferenceEquals(_running,cts)) return;
            double? percent=p.Total==0?null:p.Completed*100d/p.Total;
            string text=$"Recognising ammunition · {p.Completed} / {p.Total} slots";
            CurrentState.Text=text;SetActivity(text,percent);
        });

    private void RestoreWithoutActivation()
    {if(_closing) return;bool activate=ShowActivated;ShowActivated=false;Show();ShowActivated=activate;}

    private void OpenSettings_Click(object sender,RoutedEventArgs e)
    { SelectPage(SettingsPage);SettingsPage.ScrollToTop(); }

    private void BackHome_Click(object sender,RoutedEventArgs e)
    { ShowHomeMode(_settings.ItemHomeMode); }

    private void ChangeHotkey_Click(object sender,RoutedEventArgs e)
    { HotkeyBox.Visibility=Visibility.Visible;HotkeyBox.Focus();HotkeyBox.IsDropDownOpen=true; }

    private void Hotkey_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!_formReady || HotkeyBox.SelectedItem is not ComboBoxItem choice) return;
        string previous=_settings.Hotkey;
        _settings.Hotkey=choice.Content.ToString()??previous;
        try { _settings.Save(); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            _settings.Hotkey=previous;
            _formReady=false;
            HotkeyBox.SelectedItem=HotkeyBox.Items.Cast<ComboBoxItem>().First(i=>(string)i.Content==previous);
            _formReady=true;
            MessageBox.Show(this,error.Message,"Could not save hotkey");return;
        }
        RefreshHotkeyHelp();
        bool registering=_handle!=IntPtr.Zero && System.Windows.Application.Current is not App {IsStartupCheck:true};
        if(registering) TryRegisterHotkey();
        if(_overlayMode!=OverlayMode.Off) ShowOverlayMode(_overlayMode);
        else CurrentState.Text=$"Shortcut saved · {_settings.Hotkey} cycles the highlights";
        if(registering && !_registered) CurrentState.Text=$"Could not register {_settings.Hotkey} — another application may use it";
        HotkeyBox.Visibility=Visibility.Collapsed;
    }

    private bool SaveHomeThreshold()
    {
        if(!_formReady) return true;
        if(!int.TryParse(ThresholdBox.Text,out int threshold) || threshold<0 || threshold>120)
        { ThresholdError.Text="Enter a penetration value from 0 to 120.";ThresholdError.Visibility=Visibility.Visible;return false; }
        int previous=_settings.MinimumPenetration;
        _settings.MinimumPenetration=threshold;
        try { if(previous!=threshold) _settings.Save(); }
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        { _settings.MinimumPenetration=previous;ThresholdError.Text="Could not save: "+error.Message;ThresholdError.Visibility=Visibility.Visible;return false; }
        ThresholdError.Visibility=Visibility.Collapsed;
        ThresholdBox.Text=threshold.ToString();
        RefreshHotkeyHelp();
        if(previous!=threshold)
        { HideOverlay();CurrentState.Text=$"Rule saved · Keep penetration => {threshold} · next scan uses this rule"; }
        return true;
    }

    private void Threshold_LostFocus(object sender,KeyboardFocusChangedEventArgs e) => SaveHomeThreshold();
    private void Threshold_KeyDown(object sender,KeyEventArgs e)
    { if(e.Key==Key.Enter) { e.Handled=true;if(SaveHomeThreshold()) ScanButton.Focus(); } }
    private void IncreaseThreshold_Click(object sender,RoutedEventArgs e) => StepThreshold(1);
    private void DecreaseThreshold_Click(object sender,RoutedEventArgs e) => StepThreshold(-1);
    private void StepThreshold(int delta)
    { ThresholdBox.Text=Math.Clamp((int.TryParse(ThresholdBox.Text,out int value)?value:_settings.MinimumPenetration)+delta,0,120).ToString();SaveHomeThreshold(); }

    private async void Scan_Click(object sender,RoutedEventArgs e)
    {
        if(_running is not null) {await ToggleOverlayAsync();return;}
        if(!SaveHomeThreshold()) {ThresholdBox.Focus();return;}
        if(_overlayMode!=OverlayMode.Off) {await ToggleOverlayAsync();return;}
        using var countdown=CancellationTokenSource.CreateLinkedTokenSource(_dataLifetime.Token);
        _scanCountdown=countdown;
        ScanButton.IsEnabled=false;
        try
        {
            // Clicking our window makes it foreground. Hide it and let the user
            // focus Tarkov before asking the unchanged foreground-monitor capture.
            for(int seconds=3;seconds>0;seconds--)
            { CurrentState.Text=$"Switch to Tarkov · scanning in {seconds}…";SetActivity(CurrentState.Text);await Task.Delay(1000,countdown.Token); }
            countdown.Token.ThrowIfCancellationRequested();
            _scanCountdown=null;
            _restoreAfterCapture=true;
            await ToggleOverlayAsync();
        }
        catch(OperationCanceledException) { if(!_closing) {ClearActivity();CurrentState.Text="Scan cancelled";} }
        finally
        {
            _scanCountdown=null;
            _restoreAfterCapture=false;
            if(!_closing)
            {
                ScanButton.IsEnabled=true;
                RestoreWithoutActivation();
            }
        }
    }

    private bool SaveForm()
    {
        if (!int.TryParse(ThresholdBox.Text,out int threshold) || threshold<0 || threshold>120
            || !int.TryParse(SlotSizeBox.Text,out int cell) || cell<40 || cell>160)
        {
            MessageBox.Show(this,"Penetration threshold must be 0–120 and slot size 40–160 pixels.","Invalid settings");
            return false;
        }
        var hotkey=((ComboBoxItem)HotkeyBox.SelectedItem).Content.ToString() ?? "F10";
        bool changed=hotkey!=_settings.Hotkey;
        _settings.Hotkey=hotkey;
        _settings.MinimumPenetration=threshold;
        _settings.CellSize=cell;
        _settings.ShowSellHighlights=ShowRedBox.IsChecked==true;
        _settings.ShowPrices=ShowPricesBox.IsChecked==true;
        _settings.ShowArmorRatings=ShowArmorRatingsBox.IsChecked==true;
        _settings.TargetArmorClass=ArmorClassBox.SelectedIndex+1;
        _settings.Save();
        RefreshHotkeyHelp();
        if (changed && _handle!=IntPtr.Zero) TryRegisterHotkey();
        return true;
    }

    private void Save_Click(object sender,RoutedEventArgs e)
    {
        int previousCutoff=_settings.MinimumPenetration;
        if (SaveForm())
        {
            if (previousCutoff!=_settings.MinimumPenetration)
            {
                HideOverlay();
                CurrentState.Text=_registered
                    ? $"Settings saved · Pen => {_settings.MinimumPenetration} · {_settings.Hotkey} starts a new scan"
                    : $"Settings saved; could not register {_settings.Hotkey}";
            }
            else if (_overlayMode != OverlayMode.Off) ShowOverlayMode(_overlayMode);
            else CurrentState.Text=_registered ? $"Settings saved · {_settings.Hotkey} scans / hides highlights modes" : $"Settings saved; could not register {_settings.Hotkey}";
        }
    }

    private sealed record RecognitionModel(AmmoCatalog Catalog,AmmoScanner Scanner,string Fingerprint,
        int GridReferences,int MaskedReferences,IReadOnlyList<VerifiedAmmoItem>? VisualItems=null,string? StatsDescription=null);

    private RecognitionModel BuildRecognitionModel(AmmoMetadataSnapshot snapshot,IReadOnlyList<IconReference> currentReferences,
        IReadOnlyList<MaskedIconReference> maskedReferences)
        =>ComposeRecognitionModel(_starterCatalog.WithCurrentItems(snapshot.Items),snapshot.VisualItems.ToArray(),currentReferences,maskedReferences)
            with {StatsDescription=$"PvP stats snapshot {snapshot.RetrievedAt:yyyy-MM-dd}; refresh ammo data for updates"};

    private RecognitionModel ComposeRecognitionModel(AmmoCatalog catalog,IReadOnlyList<VerifiedAmmoItem> trusted,
        IReadOnlyList<IconReference> currentReferences,IReadOnlyList<MaskedIconReference> maskedReferences)
    {
        var grid=AmmoLibrary.PreferNewer(_library?.GridReferences(trusted)??[],currentReferences,r=>r.ItemId,r=>r.Source);
        var bodies=AmmoLibrary.PreferNewer(_library?.MaskedReferences(trusted.Where(i=>!i.IsPack))??[],maskedReferences,r=>r.ItemId,r=>r.Source);
        var references=_starterReferences.Concat(grid).ToArray();
        return new(catalog,new AmmoScanner(catalog,references,bodies,trusted,_library?.TitleFont(),_library),
            ModelFingerprint(catalog,references,bodies,trusted),grid.Count,bodies.Count,trusted);
    }

    private AmmoMetadataSnapshot PreferBundledSnapshot(AmmoMetadataSnapshot snapshot)
        =>_library is not null && (snapshot.Items.Count==0 || snapshot.RetrievedAt<_library.CapturedAt)
            ?_library.Snapshot with {Diagnostics=snapshot.Diagnostics.Concat([
                $"Using bundled PvP data captured {_library.CapturedAt:yyyy-MM-dd}"]).ToArray()}:snapshot;

    private static string ModelFingerprint(AmmoCatalog catalog,IReadOnlyList<IconReference> references,
        IReadOnlyList<MaskedIconReference>? maskedReferences=null,IReadOnlyList<VerifiedAmmoItem>? trustedItems=null)
    {
        var serialized=JsonSerializer.Serialize(new
        {
            RecognitionRevision="trader-price-digit-retry-and-keep-agreement",
            Entries=catalog.Entries.OrderBy(e => e.Calibre,StringComparer.Ordinal).ThenBy(e => e.Code,StringComparer.Ordinal),
            References=references.OrderBy(r => r.Calibre,StringComparer.Ordinal).ThenBy(r => r.Code,StringComparer.Ordinal)
                .ThenBy(r => ReferenceSourceHash(r.Source),StringComparer.Ordinal).Select(r => new
            {
                r.Code,r.Calibre,r.Features,r.CalibreVerified,r.LabelFeatures,r.Presentation,r.ItemId,r.CalibreAlternativeIds,
                SourceSha256=ReferenceSourceHash(r.Source)
            }),
            MaskedReferences=(maskedReferences ?? []).OrderBy(r => r.ItemId,StringComparer.Ordinal)
                .Select(r => new { r.ItemId,r.Code,r.Calibre,r.Version,r.BodyRgb,r.OpaqueMask,
                    SourceSha256=ReferenceSourceHash(r.Source) }),
            TrustedItems=(trustedItems ?? []).OrderBy(item => item.ItemId,StringComparer.Ordinal)
                .Select(item => new { item.ItemId,item.Code,item.Calibre,item.Penetration,item.FullName,item.Width,item.Height,item.ContentsAmmoItemId,item.PackCount,item.PenetrationApplicable })
        },HybridRecognizer.JsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(serialized)));
    }

    private static string ReferenceSourceHash(string? source)
        => (source ?? "").Split(';').Select(part => part.Trim())
            .FirstOrDefault(part => part.StartsWith("sha256=",StringComparison.Ordinal)) ?? "";

    private async Task ApplyRecognitionModelAsync(RecognitionModel model,CancellationToken cancellation)
    {
        await Dispatcher.InvokeAsync(() =>
        {
            if (_closing || cancellation.IsCancellationRequested) return;
            if(model.Fingerprint==_recognitionFingerprint) return;
            bool hadScan=_running is not null || _lastScan is not null || _lastMarket is not null;
            if (hadScan) HideOverlay();
            _catalog=model.Catalog;
            _scanner=model.Scanner;
            _activeVisualItems=model.VisualItems ?? _datedVisualItems;
            _marketDataDescription=model.StatsDescription??"Dated July 2026 PvE stats";
            _recognitionFingerprint=model.Fingerprint;
            RefreshRegions();
            if (hadScan) CurrentState.Text=$"Ammunition data updated · {_settings.Hotkey} starts a new scan";
        });
    }

    private async void RefreshAmmoData_Click(object sender,RoutedEventArgs e)
        => await RefreshAmmoDataAsync(forceIcons:true);

    private async void ImportIcons_Click(object sender,RoutedEventArgs e)
    {
        if(_refreshingAmmoData || _closing) return;
        _refreshingAmmoData=true;RefreshAmmoDataButton.IsEnabled=false;
        var cancellation=_dataLifetime.Token;
        try
        {
            FailureDiagnostics.TryWriteStage(ImageImportLogFile,"Opening folder picker");
            var dialog=new OpenFolderDialog { Title="Choose the extracted image library containing manifest.json and icons" };
            if(dialog.ShowDialog(this)!=true || _closing)
            {
                FailureDiagnostics.TryWriteStage(ImageImportLogFile,"Folder selection cancelled");
                return;
            }
            string directory=dialog.FolderName;
            var items=_activeVisualItems.ToArray();
            var catalog=_catalog;
            string statsDescription=_marketDataDescription;
            AmmoDataState.Text="Checking bullet image library…";
            FailureDiagnostics.TryWriteStage(ImageImportLogFile,"Folder selected; validating and decoding local images");
            using var client=new System.Net.Http.HttpClient();
            var imported=await Task.Run(()=>new MaskedReferenceBootstrap(client,ReferenceImageDecoder.DecodeAlpha)
                .ImportLocalAsync(directory,items,MaskedReferenceCacheFile,cancellation),cancellation);
            FailureDiagnostics.TryWriteStage(ImageImportLogFile,$"{imported.Downloaded} images imported; constructing recognition model");
            var model=await Task.Run(()=>
            {
                return ComposeRecognitionModel(catalog,items,ReferenceBootstrap.LoadCache(ReferenceCacheFile,items),imported.References)
                    with {StatsDescription=statsDescription};
            },cancellation);
            FailureDiagnostics.TryWriteStage(ImageImportLogFile,"Recognition model built; applying update");
            await ApplyRecognitionModelAsync(model,cancellation);
            FailureDiagnostics.TryWriteStage(ImageImportLogFile,"Import completed");
            if(!_closing) AmmoDataState.Text=$"{imported.Downloaded} bullet images imported · {imported.Failed} rejected · existing penetration data retained";
        }
        catch(OperationCanceledException) { FailureDiagnostics.TryWriteStage(ImageImportLogFile,"Import cancelled"); }
        catch(Exception error) when(FailureDiagnostics.IsRecoverable(error))
        {
            FailureDiagnostics.TryWrite(App.ErrorLogPath,"Bullet image import",error);
            FailureDiagnostics.TryWriteStage(ImageImportLogFile,"Import failed; see last-error.txt");
            if(!_closing)
            {
                AmmoDataState.Text="Image import failed; existing references retained. Details: %LOCALAPPDATA%\\StashLens\\last-error.txt";
                MessageBox.Show(this,error.Message+"\n\nDetails saved to "+App.ErrorLogPath,"Bullet image import");
            }
        }
        finally
        {
            _refreshingAmmoData=false;
            if(!_closing) RefreshAmmoDataButton.IsEnabled=true;
            else _dataLifetime.Dispose();
        }
    }

    private async Task RefreshAmmoDataAsync(bool loadCacheFirst=false,bool forceIcons=false)
    {
        if (_refreshingAmmoData || _closing) return;
        _refreshingAmmoData=true;
        RefreshAmmoDataButton.IsEnabled=false;
        AmmoDataState.Text="Refreshing ammunition data…";
        var cancellation=_dataLifetime.Token;
        var diagnostics=new List<string>();
        try
        {
            if (loadCacheFirst)
            {
                var cached=await Task.Run(() =>
                {
                    var snapshot=PreferBundledSnapshot(AmmoMetadataService.LoadCache(MetadataCacheFile));
                    var references=ReferenceBootstrap.LoadCache(ReferenceCacheFile,snapshot.VisualItems);
                    var maskedReferences=MaskedReferenceBootstrap.LoadCache(MaskedReferenceCacheFile,snapshot.Items);
                    return (Snapshot:snapshot,Model:BuildRecognitionModel(snapshot,references,maskedReferences));
                },cancellation);
                if (cached.Snapshot.Items.Count>0)
                {
                    await ApplyRecognitionModelAsync(cached.Model,cancellation);
                    AmmoDataState.Text=AmmoDataDescription(cached.Snapshot,cached.Model)+" · refreshing…";
                }
            }

            using var handler=new System.Net.Http.HttpClientHandler { AllowAutoRedirect=false };
            using var client=new System.Net.Http.HttpClient(handler) { Timeout=TimeSpan.FromSeconds(20) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(AppBranding.HttpUserAgent);
            var snapshot=await Task.Run(() => new AmmoMetadataService(client).GetCurrentAsync(MetadataCacheFile,cancellation,
                forceRefresh:loadCacheFirst || forceIcons),cancellation);
            snapshot=PreferBundledSnapshot(snapshot);
            diagnostics.AddRange(snapshot.Diagnostics);
            if (snapshot.Items.Count==0)
            {
                // Stats and packet images are separate services. Dated exact contents
                // remain labelled as dated; a failed stats refresh need not block images.
                if (!_closing) AmmoDataState.Text="Current stats unavailable · retrieving dated round/packet references…";
                var fallbackGridTask=Task.Run(()=>new ReferenceBootstrap(client,ReferenceImageDecoder.Decode)
                    .BuildAsync(_datedVisualItems,ReferenceCacheFile,cancellation,forceIcons),cancellation);
                var bodiesTask=Task.Run(()=>new MaskedReferenceBootstrap(client,ReferenceImageDecoder.DecodeAlpha)
                    .BuildAsync(_datedVisualItems.Where(i=>!i.IsPack),MaskedReferenceCacheFile,cancellation,forceIcons),cancellation);
                await Task.WhenAll(fallbackGridTask,bodiesTask);
                var packets=await fallbackGridTask;
                var bodies=await bodiesTask;
                diagnostics.AddRange(packets.Diagnostics);diagnostics.AddRange(bodies.Diagnostics);
                var fallback=await Task.Run(()=>new RecognitionModel(_starterCatalog,
                    new AmmoScanner(_starterCatalog,_starterReferences.Concat(packets.References).ToArray(),bodies.References,_datedVisualItems),
                    ModelFingerprint(_starterCatalog,_starterReferences.Concat(packets.References).ToArray(),bodies.References,_datedVisualItems),
                    packets.References.Count,bodies.References.Count,_datedVisualItems),cancellation);
                await ApplyRecognitionModelAsync(fallback,cancellation);
                if (!_closing) AmmoDataState.Text=$"Current stats unavailable · {packets.References.Count} grid / {bodies.References.Count} bullet refs · dated July 2026 PvE stats"
                    +ImageCacheStatus(packets.CacheSaved, bodies.CacheSaved);
                return;
            }
            var cachedModel=await Task.Run(() => BuildRecognitionModel(snapshot,
                ReferenceBootstrap.LoadCache(ReferenceCacheFile,snapshot.VisualItems),
                MaskedReferenceBootstrap.LoadCache(MaskedReferenceCacheFile,snapshot.Items)),cancellation);
            await ApplyRecognitionModelAsync(cachedModel,cancellation);
            if (!_closing) AmmoDataState.Text=AmmoDataDescription(snapshot,cachedModel)+" · updating bullet images…";

            // Both immutable reference sets are bound to this same metadata
            // snapshot. Their independent cache files permit concurrent refresh.
            var gridTask=Task.Run(() => new ReferenceBootstrap(client,ReferenceImageDecoder.Decode)
                .BuildAsync(snapshot.VisualItems,ReferenceCacheFile,cancellation,forceIcons),cancellation);
            var maskedTask=Task.Run(() => new MaskedReferenceBootstrap(client,ReferenceImageDecoder.DecodeAlpha)
                .BuildAsync(snapshot.Items,MaskedReferenceCacheFile,cancellation,forceIcons),cancellation);
            await Task.WhenAll(gridTask,maskedTask);
            var gridResult=await gridTask;
            var maskedResult=await maskedTask;
            diagnostics.AddRange(gridResult.Diagnostics);
            diagnostics.AddRange(maskedResult.Diagnostics);
            var model=await Task.Run(() => BuildRecognitionModel(snapshot,gridResult.References,maskedResult.References),cancellation);
            await ApplyRecognitionModelAsync(model,cancellation);
            if (!_closing) AmmoDataState.Text=AmmoDataDescription(snapshot,model)
                +$" · {gridResult.Downloaded+maskedResult.Downloaded} images downloaded, {gridResult.Reused+maskedResult.Reused} reused"
                +(gridResult.Failed+maskedResult.Failed>0 ? $" · {gridResult.Failed+maskedResult.Failed} unavailable" : "")
                +ImageCacheStatus(gridResult.CacheSaved, maskedResult.CacheSaved);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (FailureDiagnostics.IsRecoverable(ex))
        {
            FailureDiagnostics.TryWrite(App.ErrorLogPath,"Ammunition data/image refresh",ex);
            diagnostics.Add("Refresh unavailable: "+ex);
            if (!_closing) AmmoDataState.Text="Ammunition refresh unavailable; existing data remains usable. Details: %LOCALAPPDATA%\\StashLens\\last-error.txt";
        }
        finally
        {
            WriteAmmoDataDiagnostics(diagnostics);
            _refreshingAmmoData=false;
            if (!_closing) RefreshAmmoDataButton.IsEnabled=true;
            else _dataLifetime.Dispose();
        }
    }

    private static string ImageCacheStatus(bool gridSaved, bool bulletSaved)
        => gridSaved && bulletSaved ? "" : " · could not save all images to cache. Refreshed images are available for this session.";

    private static string AmmoDataDescription(AmmoMetadataSnapshot snapshot,RecognitionModel model)
    {
        string age=snapshot.FromCache ? $"saved {snapshot.RetrievedAt.ToLocalTime():g}"
            : $"updated {snapshot.RetrievedAt.ToLocalTime():g}";
        if (snapshot.IsStale) age+=" (older saved data)";
        if (snapshot.FromCache && snapshot.Diagnostics.Any(d => d.Contains("refresh unavailable",StringComparison.OrdinalIgnoreCase)))
            age+="; refresh unavailable";
        return $"{snapshot.Items.Count(i=>i.PenetrationApplicable)} ammo / {snapshot.Packs?.Count ?? 0} packet identities · {snapshot.Items.Count(i=>!i.PenetrationApplicable)} support items ignored · {model.GridReferences} grid / {model.MaskedReferences} bullet image references · {age}";
    }

    private static void WriteAmmoDataDiagnostics(IEnumerable<string> diagnostics)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            File.WriteAllLines(Path.Combine(DataFolder,"last-ammo-data-diagnostics.txt"),diagnostics);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void AmmoPreferences_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new AmmoPreferencesWindow(_catalog,_settings.AmmoPreferences ?? new()) { Owner=this };
        if (dialog.ShowDialog()!=true) return;
        var previous=AmmoPreferenceRules.Copy(_settings.AmmoPreferences);
        _settings.AmmoPreferences=dialog.Preferences;
        try { _settings.Save(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _settings.AmmoPreferences=previous;
            MessageBox.Show(this,ex.Message,"Could not save ammunition preferences");
            return;
        }
        HideOverlay();
        CurrentState.Text=$"Ammo preferences saved · {_settings.Hotkey} starts a new scan";
    }

    private void AmmoLibrary_Click(object sender,RoutedEventArgs e)
    {
        if(_library is null) { MessageBox.Show(this,"The local library could not be verified. Rebuild from the complete source ZIP.","Ammo library");return; }
        new AmmoLibraryWindow(_library,_settings.TargetArmorClass) {Owner=this}.ShowDialog();
    }

    private async void RefreshPrices_Click(object sender, RoutedEventArgs e) => await RefreshPricesAsync();
    private async Task RefreshPricesAsync()
    {
        if (_refreshingPrices) return;
        _refreshingPrices = true;
        PriceState.Text = "Refreshing approximate PvP market prices…";
        try
        {
            using var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            client.DefaultRequestHeaders.UserAgent.ParseAdd(AppBranding.HttpUserAgent);
            var prices = await AmmoPrices.FetchAsync(client, CancellationToken.None);
            if (prices.Count == 0) throw new InvalidDataException("No supported ammunition price quotes returned");
            prices.Save(PriceCacheFile);
            _prices = prices;
            PriceState.Text = $"{prices.Count} cached price quotes · ~₽/round · tarkov.dev · {DateTime.Now:g}";
            if (_overlayMode != OverlayMode.Off) ShowOverlayMode(_overlayMode);
        }
        catch (Exception ex) when (ex is System.Net.Http.HttpRequestException or TaskCanceledException
            or IOException or System.Text.Json.JsonException or UnauthorizedAccessException or InvalidOperationException)
        { PriceState.Text = "Price refresh unavailable; valid cached quotes remain usable. Recognition works offline."; }
        finally { _refreshingPrices = false; }
    }

    private void HideOverlay()
    {
        _running?.Cancel();
        _overlayMode = OverlayMode.Off;
        _lastScan = null;
        _lastMarket = null;
        if (_overlay is not null) { _overlay.Close();_overlay=null; }
        CurrentState.Text="Overlay hidden";
        ClearActivity();
        UpdateScanAction();
    }

    private void CompleteInventoryScan(ScanSummary result,System.Drawing.Rectangle bounds)
    {_lastScan=result;_lastBounds=bounds;ShowOverlayMode(OverlayMode.RedGreenOrange);}

    private void ShowOverlayMode(OverlayMode mode)
    {
        if(_lastMarket is not null) {if(mode==OverlayMode.Off) HideOverlay();else ShowMarketOverlay();return;}
        if (mode == OverlayMode.Off || _lastScan is null) { HideOverlay(); return; }
        _overlay?.Close();
        _overlayMode = mode;
        var hits = (_lastScan.Results ?? Array.Empty<SlotResult>())
            .Where(r => OverlayModes.Includes(mode, r.Decision, r.Empty)
                && (r.Decision != AmmoDecision.Unknown || r.PlausibleAmmo))
            .Select(r => new AmmoHit(r.Bounds, r.DisplayCode ?? "Uncertain ammunition",
                r.Penetration is null ? r.Reason : $"{r.Calibre} · Pen {r.Penetration}", r.Decision, (float)r.Confidence,
                _settings.ShowPrices && r.Decision != AmmoDecision.Unknown ? _prices.Label(r.Code, r.Calibre, DateTimeOffset.UtcNow) : null,
                _settings.ShowArmorRatings && r.Decision!=AmmoDecision.Unknown
                    ?_library?.Rating(r.Code,r.Calibre,r.Penetration,_settings.TargetArmorClass):null,
                OverlayLabel:r.Reason.Contains("explicit ammo preference: SELL",StringComparison.Ordinal)?"SELL OVERRIDE":null)).ToList();
        _overlay = new OverlayWindow(_lastBounds, hits);
        _overlay.Show();
        CurrentState.Text = $"{OverlayModes.Label(mode)} · {_lastScan.Sell} red · {_lastScan.Keep} green · {_lastScan.Uncertain} orange · Pen => {_settings.MinimumPenetration} · {_settings.Hotkey} hides highlights";
        SetActivity("Highlights ready",100);
        UpdateScanAction();
    }

    private async Task ToggleOverlayAsync()
    {
        if(_changingOverlay || _updating || _updatePromptOpen) return;
        _kappaScan?.Cancel();
        if(_settings.ItemHomeMode==0)ShowHomeMode(1,true);
        _pendingItemClick?.Cancel();
        if(_itemRunning is not null)
        {
            _itemRunning.Cancel();await _itemGate.WaitAsync();_itemGate.Release();
            if(_closing)return;
        }
        if (_running is not null) { HideOverlay(); return; }
        if (_overlayMode != OverlayMode.Off)
        {
            var previous=_overlayMode;var scan=_lastScan;
            _changingOverlay=true;UpdateScanAction();SetActivity("Updating highlights…");
            try
            {
                await Dispatcher.Yield(DispatcherPriority.Render);
                if(!_closing && ReferenceEquals(scan,_lastScan) && previous==_overlayMode)
                    ShowOverlayMode(OverlayMode.Off);
            }
            finally {_changingOverlay=false;if(!_closing) UpdateScanAction();}
            return;
        }
        if (_hoverWaitingAt.HasValue) ClearBusyItemFeedback("Ready · hover over an item");
        else _itemCard?.Dismiss();
        var cts = new CancellationTokenSource();
        _running = cts;UpdateScanAction();
        var scanSettings = _settings.Snapshot();
        var scanner=_scanner;
        string fingerprint=_recognitionFingerprint;
        string version=AppBranding.BuildVersion;
        var progress=scanSettings.ScanTarget==ScanTarget.Market?TrackMarketScan(cts):TrackScan(cts);
        var marketItems=_activeVisualItems.Where(i=>!i.IsPack).ToArray();
        string marketData=_marketDataDescription;
        CurrentState.Text="Capturing foreground monitor…";SetActivity(CurrentState.Text);
        try
        {
            await Dispatcher.Yield(DispatcherPriority.Render);
            cts.Token.ThrowIfCancellationRequested();
            bool marketCapture=scanSettings.ScanTarget==ScanTarget.Market;
            if(_restoreAfterCapture && !marketCapture) {Hide();await Task.Delay(120,cts.Token);}
            using var capture = marketCapture
                ? await CaptureMarketMonitorAsync(() => ItemCapture.ForegroundMonitor(_kappaOverlay), cts.Token)
                : ItemCapture.ForegroundMonitor(_kappaOverlay);
            if(_restoreAfterCapture) {if(!marketCapture) RestoreWithoutActivation();ScanButton.IsEnabled=true;}
            if(scanSettings.ScanTarget==ScanTarget.Market)
            {
                var market=await Task.Run(()=>new MarketScanner().Scan(capture.Image,marketItems,marketData,
                    scanSettings.MinimumOcrConfidence,cts.Token,progress),cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                _lastBounds=capture.Bounds;_lastMarket=market;
                SaveMarketDiagnostics(market);
                if(market.Offers.Count==0) {ClearActivity();CurrentState.Text="No full ammunition offer names found — open the market list or test its screenshot.";return;}
                ShowMarketOverlay();return;
            }
            CurrentState.Text="Detecting inventory grids…";SetActivity(CurrentState.Text);
            var result = await Task.Run(() =>
            {
                var cells = _detector.Detect(capture.Image, cts.Token);
                ScanSummary summary;
                if (cells.Count == 0)
                {
                    var fallback = scanSettings.Regions.Where(x => x.MonitorDevice == capture.MonitorDevice).ToList();
                    summary=fallback.Count>0 ? scanner.Scan(capture.Image,fallback,scanSettings,cts.Token,progress)
                        : scanner.ScanCells(capture.Image,cells,scanSettings,cts.Token,progress);
                }
                else summary=scanner.ScanCells(capture.Image,cells,scanSettings,cts.Token,progress);
                cts.Token.ThrowIfCancellationRequested();
                RecognitionDiagnostics.TrySave(DataFolder,summary.Results??[],scanSettings.MinimumPenetration,version,fingerprint);
                SaveCapturedDiagnostic("last-ammo-frame",capture,new {Results=summary.Results,Cutoff=scanSettings.MinimumPenetration,Version=version,Model=fingerprint});
                return summary;
            }, cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            if (result.Scanned == 0)
            {
                ClearActivity();CurrentState.Text = "No ammo grids found on this monitor — try screenshot test or manual fallback";
                return;
            }
            SetActivity("Drawing highlights…");
            await Dispatcher.Yield(DispatcherPriority.Render);
            cts.Token.ThrowIfCancellationRequested();
            CompleteInventoryScan(result,capture.Bounds);
        }
        catch (OperationCanceledException) { if (!_closing) {ClearActivity();CurrentState.Text = "Scan cancelled";} }
        catch (Exception ex) { if (!_closing) { HideOverlay(); CurrentState.Text = "Scan failed"; MessageBox.Show(this, ex.Message, $"{AppBranding.DisplayName} scan error"); } }
        finally { if (ReferenceEquals(_running, cts)) _running = null; cts.Dispose();if(!_closing) UpdateScanAction(); }
    }

    private async void Calibrate_Click(object sender,RoutedEventArgs e)
    {
        if (!SaveForm()) return;
        HideOverlay();
        MessageBox.Show(this,$"Click OK, then focus Escape from Tarkov within 3 seconds. {AppBranding.DisplayName} will capture the active monitor for calibration. Drag across each ammo-box grid, keeping the title bar outside the selection.","Calibrate screenshot");
        Hide();
        await Task.Delay(3000);
        try
        {
            using var capture=ItemCapture.ForegroundMonitor(_kappaOverlay);
            var window=new CalibrationWindow(capture,_settings.CellSize,_settings.Regions) { Owner = this };
            if (window.ShowDialog()==true)
            {
                _settings.Regions.RemoveAll(x=>x.MonitorDevice==capture.MonitorDevice);
                _settings.Regions.AddRange(window.Regions);
                _settings.Save(); RefreshRegions();
            }
        }
        catch (Exception ex) { MessageBox.Show(this,ex.Message,"Calibration failed"); }
        finally { ShowSettings(); }
    }

    private async void AutoTestImage_Click(object sender,RoutedEventArgs e)
    {
        if(_running is not null || _scanCountdown is not null) {CurrentState.Text="A scan is already running; cancel it before opening a screenshot.";return;}
        var dialog=new OpenFileDialog { Filter="Screenshots (*.png;*.jpg)|*.png;*.jpg;*.jpeg",Title="Test automatic full-screen inventory detection" };
        if (dialog.ShowDialog(this)!=true || !SaveForm()) return;
        HideOverlay();
        using var cts=new CancellationTokenSource();_running=cts;UpdateScanAction();
        var settings=_settings.Snapshot();var scanner=_scanner;var fingerprint=_recognitionFingerprint;
        var progress=TrackScan(cts);
        try
        {
            CurrentState.Text="Detecting screenshot grids…";SetActivity(CurrentState.Text);
            await Dispatcher.Yield(DispatcherPriority.Render);
            using var capture=Capture.FromFile(dialog.FileName);
            var outcome=await Task.Run(()=>
            {
                var cells=_detector.Detect(capture.Image,cts.Token);
                try {return (Summary:scanner.ScanCells(capture.Image,cells,settings,cts.Token,progress),Problem:(string?)null);}
                catch(OperationCanceledException) {throw;}
                catch(Exception ex)
                {
                    // Retain the geometry preview when the native OCR adapter fails.
                    return (Summary:new ScanSummary(new List<AmmoHit>(),cells.Count,cells.Count,cells),Problem:ex.Message);
                }
            },cts.Token);
            cts.Token.ThrowIfCancellationRequested();
            var result=outcome.Summary;
            RecognitionDiagnostics.TrySave(DataFolder,result.Results??[],settings.MinimumPenetration,AppBranding.BuildVersion,fingerprint);
            CurrentState.Text=$"{result.Scanned} slots · {result.Keep} KEEP · {result.Sell} SELL · {result.Empty} empty · {result.Uncertain} uncertain ammo · {result.NonAmmo} other items";
            SetActivity(outcome.Problem is null?"Screenshot scan complete":"Grid preview ready; OCR unavailable",100);
            _running=null;UpdateScanAction();
            new ScreenshotPreviewWindow(capture,AddArmorRatings(result)) { Owner = this }.ShowDialog();
            if (outcome.Problem is not null)
                MessageBox.Show(this,$"Grid detection succeeded, but OCR could not start: {outcome.Problem}","OCR diagnostic");
        }
        catch(OperationCanceledException) {if(!_closing) {ClearActivity();CurrentState.Text="Screenshot scan cancelled";}}
        catch (Exception ex) {if(!_closing) {ClearActivity();MessageBox.Show(this,ex.Message,"Automatic screenshot test failed");}}
        finally {if(ReferenceEquals(_running,cts)) _running=null;if(!_closing) UpdateScanAction();}
    }

    private async void TestImage_Click(object sender,RoutedEventArgs e)
    {
        if(_running is not null || _scanCountdown is not null) {CurrentState.Text="A scan is already running; cancel it before opening a screenshot.";return;}
        var dialog=new OpenFileDialog { Filter="Screenshots (*.png;*.jpg)|*.png;*.jpg;*.jpeg",Title="Open screenshot to inspect grid positions" };
        if (dialog.ShowDialog(this)!=true || !SaveForm()) return;
        HideOverlay();
        using var cts=new CancellationTokenSource();
        try
        {
            using var capture=Capture.FromFile(dialog.FileName);
            var win=new CalibrationWindow(capture,_settings.CellSize,Array.Empty<ScanRegion>()) { Owner = this };
            win.ShowDialog();
            if (win.Accepted)
            {
                // A test image must never overwrite live monitor calibration.
                _running=cts;UpdateScanAction();SetActivity("Recognising selected screenshot grids…");
                var settings=_settings.Snapshot();var scanner=_scanner;var regions=win.Regions.ToArray();var progress=TrackScan(cts);
                var summary=await Task.Run(()=>scanner.Scan(capture.Image,regions,settings,cts.Token,progress),cts.Token);
                cts.Token.ThrowIfCancellationRequested();
                _running=null;UpdateScanAction();SetActivity("Screenshot scan complete",100);
                new ScreenshotPreviewWindow(capture,AddArmorRatings(summary)) { Owner = this }.ShowDialog();
            }
        }
        catch(OperationCanceledException) {if(!_closing) {ClearActivity();CurrentState.Text="Screenshot scan cancelled";}}
        catch (Exception ex) {if(!_closing) {ClearActivity();MessageBox.Show(this,ex.Message,"Screenshot test failed");}}
        finally {if(ReferenceEquals(_running,cts)) _running=null;if(!_closing) UpdateScanAction();}
    }

    private ScanSummary AddArmorRatings(ScanSummary summary)
        =>summary with {Hits=summary.Hits.Select(hit=>
        {
            var result=summary.Results?.FirstOrDefault(r=>r.Bounds==hit.Bounds);
            return hit with {ArmorRating=_settings.ShowArmorRatings && hit.Decision!=AmmoDecision.Unknown
                ?_library?.Rating(result?.Code,result?.Calibre,result?.Penetration,_settings.TargetArmorClass):null};
        }).ToList()};

    private void ShowSettings() { Show(); WindowState=WindowState.Normal;Activate(); }
    private void Tray_Click(object sender,RoutedEventArgs e) => Hide();
    private void Exit_Click(object sender,RoutedEventArgs e) => Close();
    private void Window_Closing(object? sender,CancelEventArgs e)
    {
        _closing=true;
        _goonTimer.Stop();
        _traderTimer.Stop();_traderToast?.Close();_traderSound?.Dispose();
        _kappaSound?.Dispose();
        ReleaseKappaOverlayHotkey();_kappaOverlay?.Close();
        _inspectionTimer.Stop();_hoverTimer.Stop();
        _lastItemScanImage?.Dispose();_lastItemScanImage=null;
        _pendingItemClick?.Cancel();_itemClicks?.Dispose();_itemPanel?.Close();
        _itemRunning?.Cancel();_itemCard?.Close();_itemWindow?.Close();
        if(_itemRegistered) Native.UnregisterHotKey(_handle,ItemHotkeyId);
        _scanCountdown?.Cancel();
        _dataLifetime.Cancel();
        if (!_refreshingAmmoData) _dataLifetime.Dispose();
        HideOverlay();
        if (_registered) Native.UnregisterHotKey(_handle,Native.HOTKEY_ID);
        if (_tray is not null) { _tray.Visible=false;_tray.Dispose(); }
        _trayIcon?.Dispose();
    }
}
