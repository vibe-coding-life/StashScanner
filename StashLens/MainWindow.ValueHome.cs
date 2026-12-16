using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using StashLens.Services;
using StashLens.Recognition;

namespace StashLens;

public partial class MainWindow
{
    private Task<ItemVisionReader>? _itemVisionReaderTask;
    private Task? _imageSetup;
    private readonly DispatcherTimer _inspectionTimer=new() {Interval=TimeSpan.FromSeconds(2)};
    private string? _lastDisplayedItem;
    private Task<ItemVisionReader> ReaderAsync()=>_itemVisionReaderTask??=Task.Run(()=>new ItemVisionReader(_items.Items));
    private void ShowHomeMode(int mode,bool save=false)
    {
        mode=Math.Clamp(mode,0,KappaHomeMode);_settings.ItemHomeMode=mode;
        SelectPage(mode switch { 1 => HomePage, 2 => TraderHomePage, KappaHomeMode => KappaHomePage, _ => ValueHomePage });
        if(save){_settings.Save();ConfigureItemAutomation();}
        RefreshValueHome();
    }
    private void ShowValueHome_Click(object sender,RoutedEventArgs e)=>ShowHomeMode(0,true);
    private void ShowAmmoHome_Click(object sender,RoutedEventArgs e)=>ShowHomeMode(1,true);
    private void RefreshValueHome()
    {
        ValueToggleButton.Content=_settings.AutoItemLookup?"ITEM LOOKUP IS ON":"START ITEM LOOKUP";
        AutoHoverBox.IsChecked=_settings.AutoHoverScan;
        ValueInstructions.Text=$"{(_settings.AutoHoverScan?"Hover over":_settings.ItemClickRequiresShift?"Shift + click":"Click")} an item in Tarkov. Point near the title to read Inspect. {_settings.ItemLookupHotkey} rescans manually.";
        ValueQuoteView();
        if(ValueDisplayBox.SelectedIndex!=_settings.ItemOverlayMode)ValueDisplayBox.SelectedIndex=Math.Clamp(_settings.ItemOverlayMode,0,2);
        ValuePinLockButton.Content=_settings.ItemPanelLocked?"Unlock panel":"Pin / lock panel";
    }
    private void ToggleValueLookup_Click(object sender,RoutedEventArgs e)
    {
        _settings.AutoItemLookup=!_settings.AutoItemLookup;AutoItemLookupBox.IsChecked=_settings.AutoItemLookup;_settings.Save();ConfigureItemAutomation();RefreshValueHome();
        ValueStateText.Text=_settings.AutoItemLookup?"Ready · click an item or open Inspect":"Item lookup paused";
    }
    private void ValueDisplay_Changed(object sender,SelectionChangedEventArgs e)
    {
        if(!_formReady)return;_settings.ItemOverlayMode=Math.Clamp(ValueDisplayBox.SelectedIndex,0,2);ItemDisplayBox.SelectedIndex=_settings.ItemOverlayMode;
        _settings.Save();ConfigureItemAutomation();
    }
    private void TogglePinLock_Click(object sender,RoutedEventArgs e)
    {
        if(_settings.ItemOverlayMode==0)_settings.ItemOverlayMode=2;
        _settings.ItemPanelLocked=!_settings.ItemPanelLocked;ItemPanelLockBox.IsChecked=_settings.ItemPanelLocked;ItemDisplayBox.SelectedIndex=_settings.ItemOverlayMode;
        _settings.Save();ConfigureItemAutomation();RefreshValueHome();
    }
    private void ValueSettings_Click(object sender,RoutedEventArgs e)
    {OpenSettings_Click(sender,e);Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>ItemLookupSection.BringIntoView()));}

    private void ValueColours_Click(object sender, RoutedEventArgs e)
    {
        var previous = _settings.ValueThresholds;
        var dialog = new ItemValueThresholdsWindow(previous) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Thresholds == previous) return;

        try
        {
            _settings.ValueThresholds = dialog.Thresholds;
            _settings.Save();
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            _settings.ValueThresholds = previous;
            ValueStateText.Text = "Could not save value colours.";
            return;
        }
        RefreshValueThresholds();
    }

    private void RefreshValueThresholds()
    {
        var limits = _settings.ValueThresholds;
        ValueBandLegend.Text = PriceTextView.ValueLegend(limits);
        ValueQuoteView().SetValueThresholds(limits);
        _itemPanel?.SetValueThresholds(limits);
        _itemCard?.SetValueThresholds(limits);
    }
    private async void ManualValueScan_Click(object sender,RoutedEventArgs e)
    {ValueStateText.Text="Switch to Tarkov · scanning in 3 seconds…";await Task.Delay(3000);if(!_closing)await LookupItemAsync();}
    private async void PrepareValueImages_Click(object sender,RoutedEventArgs e)=>await PreparePriceImagesAsync();
    private async void ImportItemImages_Click(object sender,RoutedEventArgs e)
    {
        var dialog=new Microsoft.Win32.OpenFolderDialog {Title="Choose a folder containing item-ID PNG images"};
        if(dialog.ShowDialog(this)!=true)return;
        string selected=dialog.FolderName;
        string folder=new[]{selected,Path.Combine(selected,"icons"),Path.Combine(selected,"Data","icons")}
            .FirstOrDefault(p=>Directory.Exists(p)&&Directory.EnumerateFiles(p,"*.png").Take(100).Count()>=100)??selected;
        if(Directory.EnumerateFiles(folder,"*.png").Count()<100){ValueDataState.Text="Choose the images folder containing item-ID PNG files.";return;}
        _settings.ItemImageFolder=folder;_settings.Save();_imageSetup=null;await PreparePriceImagesAsync(true);
    }
    private async Task PreparePriceImagesAsync(bool force=false)
    {
        if(_closing||System.Windows.Application.Current is App {IsStartupCheck:true})return;
        if(!force&&_itemVisionReaderTask is {IsCompletedSuccessfully:true}&&_itemVisionReaderTask.Result.IconsReady)return;
        if(_imageSetup is {IsCompleted:false}){await _imageSetup;return;}
        _imageSetup=Prepare();await _imageSetup;
        async Task Prepare()
        {
            ValueSetupProgress.Visibility=Visibility.Visible;ValueSetupProgress.IsIndeterminate=true;
            try
            {
                var reader=await ReaderAsync();
                var status=new Progress<string>(s=>{if(!_closing)ShowImageSetupStatus(s,s);});
                string path=Directory.Exists(_settings.ItemImageFolder)?_settings.ItemImageFolder:await ItemImageData.EnsureAsync(_dataLifetime.Token,status);
                ValueDataState.Text="Loading full-resolution item matcher…";
                bool cache = _settings.CacheItemTemplates;
                await _itemGate.WaitAsync(_dataLifetime.Token);
                try
                {
                    await Task.Run(() => reader.InitializeIcons(path, cache, _dataLifetime.Token));
                }
                finally { _itemGate.Release(); }
                File.WriteAllText(Path.Combine(DataFolder,"item-image-setup.json"),System.Text.Json.JsonSerializer.Serialize(new {At=DateTimeOffset.UtcNow,reader.IconsReady,reader.ReferenceFiles,reader.LoadedTemplates,ImageFolder=path,ImageCache=ItemImageData.Root,NativeVersion=OpenCvSharp.Cv2.GetVersionString()}));
                if(!_closing)ShowImageSetupStatus($"Full-resolution item images ready · {reader.LoadedTemplates:N0} templates",
                    _settings.AutoItemLookup?"Ready · click an item or open Inspect":"Item lookup paused");
            }
            catch(OperationCanceledException){if(!_closing)ValueDataState.Text="Image setup paused. Inspection-name scans remain available.";}
            catch(Exception error) when(FailureDiagnostics.IsRecoverable(error))
            {
                Recognition.FailureDiagnostics.TryWrite(Path.Combine(DataFolder,"item-image-setup-error.txt"),"Preparing item images",error);
                if(!_closing)ShowImageSetupStatus("Item images unavailable: "+error.GetBaseException().Message+" Import existing item images or retry.",
                    "Inspection-name scans ready · image setup needs attention");
            }
            finally{if(!_closing)ValueSetupProgress.Visibility=Visibility.Collapsed;}
        }
    }

    private void ShowImageSetupStatus(string details, string summary)
    {
        ValueDataState.Text=details;
        if(ValueQuoteContent.Content is not PriceTextView view || view.ScanState==PriceScanState.Idle)
            ValueStateText.Text=summary;
    }

    private void ConfigureInspectionTimer()
    {
        _inspectionTimer.Stop();_inspectionTimer.Tick-=InspectionTimer_Tick;_inspectionTimer.Tick+=InspectionTimer_Tick;
        if(_settings.AutoItemLookup&&_settings.AutoInspectionScan&&_settings.ItemDetectionMode!=2
            &&System.Windows.Application.Current is not App {IsStartupCheck:true})_inspectionTimer.Start();
    }
    private async void InspectionTimer_Tick(object? sender,EventArgs e)
    {
        if(DateTime.UtcNow-_lastConfirmedItemAt<TimeSpan.FromSeconds(_settings.ItemPriceSeconds+1))return;
        if(_closing||_updating||_updatePromptOpen||_running is not null||_itemRunning is not null||_pendingItemClick is not null||_scanCountdown is not null)return;
        nint window=Native.GetForegroundWindow();if(!ItemClickListener.IsTarkovWindow(window)||!ItemClickListener.CursorVisible)return;
        if(!await _itemGate.WaitAsync(0))return;
        try{await LookupItemCoreAsync(System.Windows.Forms.Cursor.Position,true,_dataLifetime.Token,true);}
        catch(OperationCanceledException){}
        catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)){if(!_closing)ValueStateText.Text="Inspection scan unavailable: "+error.GetBaseException().Message;}
        finally{_itemGate.Release();}
    }
    private void OpacitySlider_Changed(object sender,RoutedPropertyChangedEventArgs<double> e)
    {
        if(!_formReady)return;
        _settings.CursorPriceOpacity=CursorOpacitySlider.Value;_settings.PinnedPriceOpacity=PinnedOpacitySlider.Value;
        if(_itemCard is not null)_itemCard.Opacity=_settings.CursorPriceOpacity;
        if(_itemPanel is not null)_itemPanel.Opacity=_settings.PinnedPriceOpacity;
        if(_kappaOverlay is not null)_kappaOverlay.Opacity=_settings.PinnedPriceOpacity;
        try{_settings.Save();}catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)){ValueStateText.Text="Opacity changed; settings could not be saved.";}
    }

}
