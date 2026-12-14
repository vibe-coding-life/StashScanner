using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;
using StashLens.Models;
using StashLens.Recognition;
using StashLens.Services;
using Forms=System.Windows.Forms;

namespace StashLens;

public partial class MainWindow
{
    private const int ItemHotkeyId=0x51A6;
    private bool _itemRegistered,_refreshingItems;
    private ItemSnapshot _items=new(default,[]);
    private ItemPricesWindow? _itemWindow;
    private ItemPriceOverlay? _itemCard;
    private CancellationTokenSource? _itemRunning;
    private static string ItemCache=>Path.Combine(DataFolder,"items-current.json");
    private void InitializeTools()
    {
        if(_settings.ItemInputProfile<1){_settings.ItemClickRequiresShift=true;_settings.ItemInputProfile=1;}
        var bundled=ItemSnapshot.Load(Path.Combine(AppContext.BaseDirectory,"Assets","item-catalog.json"));
        var cached=ItemSnapshot.Load(ItemCache);_items=cached.RetrievedAt>bundled.RetrievedAt&&cached.Items.Count>=bundled.Items.Count*.8?cached:bundled;
        string[] keys={"F6","F7","F8","F9","F10","F11","F12"};
        if(!keys.Contains(_settings.ItemLookupHotkey)) _settings.ItemLookupHotkey="F8";
        ItemHotkeyBox.ItemsSource=keys;ItemHotkeyBox.SelectedItem=_settings.ItemLookupHotkey;
        DetailedItemLogsBox.IsChecked=_settings.DetailedItemDiagnostics;
        AutoInspectBox.IsChecked=_settings.AutoInspectionScan;RotatedIconsBox.IsChecked=_settings.ScanRotatedItemIcons;CacheTemplatesBox.IsChecked=_settings.CacheItemTemplates;ShiftClickBox.IsChecked=_settings.ItemClickRequiresShift;
        CursorOpacitySlider.Value=_settings.CursorPriceOpacity;PinnedOpacitySlider.Value=_settings.PinnedPriceOpacity;
        OverlayTextSlider.Value=_settings.ItemOverlayTextSize;OverlayBackdropSlider.Value=_settings.ItemOverlayBackdrop;
        ItemAnimationBox.SelectedIndex=(int)_settings.ItemOverlayMotion;
        AutoItemLookupBox.IsChecked=_settings.AutoItemLookup;
        ItemDetectionBox.SelectedIndex=Math.Clamp(_settings.ItemDetectionMode,0,2);ItemDisplayBox.SelectedIndex=Math.Clamp(_settings.ItemOverlayMode,0,2);
        ItemDurationBox.Text=_settings.ItemPriceSeconds.ToString("0.#",System.Globalization.CultureInfo.CurrentCulture);ItemPanelLockBox.IsChecked=_settings.ItemPanelLocked;
        ItemInspectionBox.IsChecked=_settings.ItemInspectionMode;
        ItemLookupState.Text=$"Left-click lookup {(_settings.AutoItemLookup?"on":"off")} · {_settings.ItemLookupHotkey} rescans · {_items.Items.Count:N0} cached identities";
        ValueStateText.Text=_settings.AutoItemLookup?"Ready · click an item or open Inspect":"Item lookup paused";
    }
    private void RegisterItemHotkey()
    {
        if(_itemRegistered) Native.UnregisterHotKey(_handle,ItemHotkeyId);
        _itemRegistered=_settings.ItemLookupHotkey!=_settings.Hotkey&&Native.RegisterHotKey(_handle,ItemHotkeyId,Native.MOD_NOREPEAT,Native.KeyCode(_settings.ItemLookupHotkey));
        ItemLookupState.Text=_itemRegistered?$"Left-click lookup {(_settings.AutoItemLookup?"on":"off")} · {_settings.ItemLookupHotkey} rescans · {_items.Items.Count:N0} cached identities":
            $"Item shortcut {_settings.ItemLookupHotkey} unavailable. Choose a different key from the ammo shortcut and other apps.";
    }
    private void ItemPrices_Click(object sender,RoutedEventArgs e)
    {
        if(_itemWindow is not null){_itemWindow.Show();_itemWindow.Activate();return;}
        _itemWindow=new ItemPricesWindow(_items,_settings.ItemLookupHotkey,_settings.ItemInspectionMode,LookupItemAsync,RefreshItemsAsync) {Owner=this};
        _itemWindow.Closed+=(_,_)=>_itemWindow=null;_itemWindow.Show();
    }
    private void SaveTools_Click(object sender,RoutedEventArgs e)
    {
        if(ItemHotkeyBox.SelectedItem is not string key) return;
        if(key==_settings.Hotkey){ItemLookupState.Text="Choose a different key from your ammunition shortcut.";return;}
        try
        {
            _settings.ItemLookupHotkey=key;_settings.ItemInspectionMode=ItemInspectionBox.IsChecked==true;
            if(!double.TryParse(ItemDurationBox.Text,out double seconds)||!double.IsFinite(seconds)||seconds is <.5 or >30){ItemLookupState.Text="Choose a display duration from 0.5 to 30 seconds.";return;}
            _settings.AutoInspectionScan=AutoInspectBox.IsChecked==true;_settings.ScanRotatedItemIcons=RotatedIconsBox.IsChecked==true;
            _settings.CacheItemTemplates=CacheTemplatesBox.IsChecked==true;_settings.ItemClickRequiresShift=ShiftClickBox.IsChecked==true;
            _settings.CursorPriceOpacity=CursorOpacitySlider.Value;_settings.PinnedPriceOpacity=PinnedOpacitySlider.Value;
            _settings.ItemOverlayTextSize=OverlayTextSlider.Value;_settings.ItemOverlayBackdrop=OverlayBackdropSlider.Value;
            _settings.ItemOverlayMotion=(ItemOverlayAnimation)ItemAnimationBox.SelectedIndex;
            _settings.AutoItemLookup=AutoItemLookupBox.IsChecked==true;_settings.ItemDetectionMode=Math.Clamp(ItemDetectionBox.SelectedIndex,0,2);
            _settings.ItemOverlayMode=Math.Clamp(ItemDisplayBox.SelectedIndex,0,2);_settings.ItemPriceSeconds=seconds;_settings.ItemPanelLocked=ItemPanelLockBox.IsChecked==true;
            _settings.Save();
            if(_handle!=IntPtr.Zero && System.Windows.Application.Current is not App {IsStartupCheck:true}) RegisterItemHotkey();
            _itemWindow?.UpdateHint(key,_settings.ItemInspectionMode);RefreshItemDisplaySettings();ConfigureItemAutomation();RefreshValueHome();
            ItemLookupState.Text="Lookup settings saved.";
        }
        catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex)){ItemLookupState.Text="Could not save settings: "+ex.Message;}
    }
    private async Task RefreshItemsAsync()
    {
        if(_refreshingItems) return;_refreshingItems=true;
        if(_itemWindow is not null){_itemWindow.RefreshButton.IsEnabled=false;_itemWindow.Status.Text="Downloading item data…";}
        try
        {
            using var client=new HttpClient {Timeout=TimeSpan.FromSeconds(45),MaxResponseContentBufferSize=32*1024*1024};
            var snapshot=await ItemCatalog.FetchAsync(client,_dataLifetime.Token);
            // Reject unexpectedly truncated catalogues; preserve the known cache on any failure.
            if(snapshot.Items.Count<Math.Max(1000,_items.Items.Count*.8)) throw new InvalidDataException("Incomplete item catalogue received");
            await Task.Run(()=>snapshot.Save(ItemCache));if(_closing)return;
            _items=snapshot;_itemWindow?.SetSnapshot(snapshot);ItemLookupState.Text=$"{snapshot.Items.Count:N0} item quotes refreshed";
        }
        catch(OperationCanceledException){if(!_closing&&_itemWindow is not null)_itemWindow.Status.Text="Refresh cancelled or timed out; cached prices retained.";}
        catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex))
        {if(!_closing){ItemLookupState.Text="Refresh unavailable; cached quotes retained.";if(_itemWindow is not null)_itemWindow.Status.Text=ItemLookupState.Text+" "+ex.GetBaseException().Message;}}
        finally{_refreshingItems=false;if(!_closing&&_itemWindow is not null)_itemWindow.RefreshButton.IsEnabled=true;}
    }
    private async Task LookupItemAsync()
    {
        if(_kappaScan is not null)return;
        if(_itemRunning is not null){_itemRunning.Cancel();return;}
        _pendingItemClick?.Cancel();
        await _itemGate.WaitAsync();
        try{await LookupItemCoreAsync(Forms.Cursor.Position,false,CancellationToken.None);}finally{_itemGate.Release();}
    }
    private async Task LookupItemCoreAsync(System.Drawing.Point cursor,bool automatic,CancellationToken request,bool inspectionPoll=false,ScreenCapture? clickFrame=null,bool hoverPoll=false,bool tooltipOnly=false)
    {
        if(_closing||_updating||_updatePromptOpen||_running is not null||_scanCountdown is not null||_kappaScan is not null)return;
        using var cts=CancellationTokenSource.CreateLinkedTokenSource(_dataLifetime.Token,request);_itemRunning=cts;
        if(hoverPoll)_hoverLookupCancelled=false;
        bool feedbackStarted=false,feedbackResolved=false;
        System.Drawing.Rectangle monitor=default;
        ItemLookupProgress.Visibility=Visibility.Visible;ItemLookupProgress.IsIndeterminate=true;
        if(_itemWindow is not null){_itemWindow.Progress.Visibility=Visibility.Visible;_itemWindow.Progress.IsIndeterminate=true;}
        void BeginFeedback(string message)
        {
            if(feedbackStarted||feedbackResolved||_closing||_itemRunning!=cts||cts.IsCancellationRequested)return;
            feedbackStarted=true;ShowItemFeedback(monitor,cursor,null,message,PriceScanState.Scanning);
        }
        try
        {
            cts.Token.ThrowIfCancellationRequested();
            nint window=Native.GetForegroundWindow();
            if(clickFrame is null&&!ItemClickListener.IsTarkovWindow(window))
            {ValueStateText.Text=ItemLookupState.Text="Switch to Tarkov before scanning an item.";return;}
            using var ownedCapture=clickFrame is null?ItemCapture.AroundCursor(window,cursor):null;
            var capture=clickFrame??ownedCapture;
            if(capture is null||!capture.Bounds.Contains(cursor))return;
            monitor=capture.MonitorBounds;
            var local=new System.Drawing.Point(cursor.X-capture.Bounds.X,cursor.Y-capture.Bounds.Y);
            bool inspection=inspectionPoll||_settings.ItemInspectionMode&&!hoverPoll,rotated=_settings.ScanRotatedItemIcons,detailed=_settings.DetailedItemDiagnostics;int mode=_settings.ItemDetectionMode;
            // Capture first; displaying the busy card must never cover its own source pixels.
            if(!inspectionPoll&&!hoverPoll)BeginFeedback("Reading item…");
            var inspectionProgress=new Progress<string>(message=>
            {
                if(hoverPoll&&ItemClickListener.IsTarkovWindow(Native.GetForegroundWindow())&&HoverLookupPolicy.SamePlace(cursor,Forms.Cursor.Position))BeginFeedback(message);
                if(inspectionPoll&&ItemClickListener.IsTarkovWindow(Native.GetForegroundWindow())
                    &&(_lastDisplayedItem is null||_itemCard is not {IsVisible:true}&&_itemPanel is not {IsVisible:true}))BeginFeedback(message);
            });
            var reader=await ReaderAsync();
            var started=Stopwatch.StartNew();
            var result=await Task.Run(()=>reader.Read(capture.Image,monitor.Size,local,mode!=2,mode!=1&&!inspectionPoll,inspection,rotated,cts.Token,
                allowInspectionFallback:!automatic||inspection||mode==1||hoverPoll,tooltipOnly:tooltipOnly,diagnosticPixels:detailed,progress:inspectionProgress,allowVisibleTooltipFallback:hoverPoll),cts.Token);
            double recognitionMilliseconds=started.Elapsed.TotalMilliseconds;
            cts.Token.ThrowIfCancellationRequested();
            bool stale=hoverPoll&&(!ItemClickListener.CursorVisible||!ItemClickListener.IsTarkovWindow(Native.GetForegroundWindow())||!HoverLookupPolicy.SamePlace(cursor,Forms.Cursor.Position));
            if(stale)_hoverLookupCancelled=true;
            if(_closing)return;
            if(result.Match.Item is {} recognized && _items.Items.FirstOrDefault(i=>i.Id==recognized.Id) is {} latest)
                result=result with {Match=result.Match with {Item=latest}};
            bool emptyInspection=inspectionPoll&&result.Match.Item is null&&!result.Attempts!.Any(a=>a.Stage=="inspection native title");
            bool emptyHover=hoverPoll&&!result.HasTarget;
            bool finalFailure=result.Match.Item is null&&(!hoverPoll||_hoverPolicy.Attempt>=3);
            if(!stale&&!emptyInspection&&!emptyHover)
            {
                if(inspectionPoll&&result.Match.Item?.Id==_lastDisplayedItem&&!feedbackStarted&&(_itemCard is {IsVisible:true}||_settings.ItemOverlayMode==1&&_itemPanel is {IsVisible:true}))
                    _itemCard?.RefreshLifetime();
                else
                {
                    string text=result.Match.Item is {} item?ItemPricesWindow.Describe(item):finalFailure
                        ?"Item not identified. Try Inspect or save scans for support."
                        :$"Waiting for the full-name tooltip · retry {_hoverPolicy.Attempt+1}/3";
                    ShowItemFeedback(monitor,cursor,result.Match.Item,text,result.Match.Item is not null?PriceScanState.Succeeded:finalFailure?PriceScanState.Failed:PriceScanState.Waiting,fromHover:hoverPoll);
                }
                _lastDisplayedItem=result.Match.Item?.Id;
                if(!inspectionPoll&&result.Match.Item is not null)_lastConfirmedItemAt=DateTime.UtcNow;
                feedbackResolved=true;
            }
            else if(feedbackStarted||hoverPoll&&_hoverWaitingAt.HasValue&&(stale||finalFailure))
            {ClearBusyItemFeedback(emptyInspection?"No Inspect window found.":"Ready · hover over an item");feedbackResolved=true;}
            // Show the answer before serializing diagnostic JSON or hashing/saving the frame.
            // One captured frame is reused; all disk I/O and full-frame measurement run off the UI thread.
            try
            {
                int hoverAttempt=hoverPoll?_hoverPolicy.Attempt:0;uint dpi=Native.GetDpiForWindow(_handle);
                var options=new {_settings.AutoItemLookup,_settings.AutoHoverScan,_settings.AutoInspectionScan,_settings.ItemInspectionMode,_settings.ScanRotatedItemIcons,
                    _settings.CacheItemTemplates,_settings.ItemClickRequiresShift,_settings.ItemImageFolder,DetailedItemDiagnostics=detailed};
                var json=await Task.Run(()=>
                {
                    var diagnostics=new {Version=AppBranding.BuildVersion,At=DateTimeOffset.UtcNow,CapturedAt=capture.CapturedAt,Automatic=automatic,
                        TooltipOnly=tooltipOnly,VisibleTooltipFallback=hoverPoll,HoverAttempt=hoverAttempt,Trigger=inspectionPoll?"inspection":hoverPoll?"hover":automatic?"click":"manual",Cursor=local,Monitor=monitor,CaptureBounds=capture.Bounds,Detection=mode,Inspection=inspection,
                        ImageIndexInitialized=reader.IconsReady,ReferenceFiles=reader.ReferenceFiles,LoadedTemplates=reader.LoadedTemplates,
                        Match=result.Match,TargetDetected=result.HasTarget,DiscardedForCursorChange=stale,Displayed=!stale&&!emptyInspection&&!emptyHover,
                        Engine=result.Method,RawTitle=result.RawTitle,Confidence=result.Confidence,Scale=result.Scale,
                        ImageCandidateId=result.ImageCandidateId,ImageConfidence=result.ImageConfidence,Attempts=result.Attempts,
                        Capture=detailed?ItemScanHistory.Measure(capture.Image):null,
                        Environment=new {OS=Environment.OSVersion.VersionString,Runtime=System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription,
                            Is64Bit=Environment.Is64BitProcess,UiCulture=System.Globalization.CultureInfo.CurrentUICulture.Name,
                            NativeDpi=dpi,ProcessingMilliseconds=recognitionMilliseconds,TextOcrEngines=reader.TextEnginesLoaded,ExactTextCacheHits=reader.TextCacheHits},Options=options};
                    string value=System.Text.Json.JsonSerializer.Serialize(diagnostics,new System.Text.Json.JsonSerializerOptions {WriteIndented=true});
                    Directory.CreateDirectory(DataFolder);
                    _itemDiagnosticGate.Wait();
                    try
                    {
                        File.WriteAllText(Path.Combine(DataFolder,inspectionPoll?"last-item-inspection-recognition.json":hoverPoll?"last-item-hover-recognition.json":automatic?"last-item-click-recognition.json":"last-item-manual-recognition.json"),value);
                        if(!inspectionPoll&&!hoverPoll||!stale&&result.Match.Item is not null)File.WriteAllText(Path.Combine(DataFolder,"last-item-recognition.json"),value);
                        // A later successful hover must not erase the last actual failed item's exact crops.
                        if(!stale&&!emptyInspection&&!emptyHover&&finalFailure)File.WriteAllText(Path.Combine(DataFolder,"last-item-failed-recognition.json"),value);
                    }
                    finally{_itemDiagnosticGate.Release();}
                    return value;
                });
                if(!_closing)
                {
                    bool actualFailure=!stale&&!emptyInspection&&!emptyHover&&finalFailure;
                    if(!inspectionPoll&&!hoverPoll||!stale&&result.Match.Item is not null||actualFailure)RememberItemScan(capture,json);
                    QueueItemScanHistory(capture,json,inspectionPoll,hoverPoll,prioritize:hoverPoll&&actualFailure);
                }
            }
            catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex)){}
        }
        catch(OperationCanceledException)
        {if(hoverPoll)_hoverLookupCancelled=true;if(!_closing&&(feedbackStarted||hoverPoll&&_hoverWaitingAt.HasValue)){ClearBusyItemFeedback(hoverPoll?"Ready · hover over an item":"Item lookup cancelled.");feedbackResolved=true;}}
        catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex))
        {
            FailureDiagnostics.TryWrite(Path.Combine(DataFolder,"item-recognition-error.txt"),"Item recognition",ex);
            if(!_closing)
            {
                const string text="Item recognition failed. Save scans for support.";
                if(!monitor.IsEmpty){ShowItemFeedback(monitor,cursor,null,text,PriceScanState.Failed);feedbackResolved=true;}
                else ValueStateText.Text=ItemLookupState.Text=text;
            }
        }
        finally
        {
            if(_itemRunning==cts)
            {
                _itemRunning=null;
                if(!_closing)
                {
                    if(feedbackStarted&&!feedbackResolved)ClearBusyItemFeedback("Ready · hover over an item");
                    ItemLookupProgress.Visibility=Visibility.Collapsed;
                    if(_itemWindow is not null)_itemWindow.Progress.Visibility=Visibility.Collapsed;
                }
            }
        }
    }
}
