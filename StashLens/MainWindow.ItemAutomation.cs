using System.Windows;
using StashLens.Services;
using StashLens.Recognition;

namespace StashLens;

public partial class MainWindow
{
    private ItemClickListener? _itemClicks;
    private CancellationTokenSource? _pendingItemClick;
    private readonly SemaphoreSlim _itemGate=new(1,1);
    private ItemPricePanel? _itemPanel;
    private DateTime _lastConfirmedItemAt;
    private System.Drawing.Point? _hoverScanAnchor;
    private bool _hoverLookupCancelled;
    private readonly System.Windows.Threading.DispatcherTimer _hoverTimer=new() {Interval=TimeSpan.FromMilliseconds(200)};
    private readonly HoverLookupPolicy _hoverPolicy=new();
    private readonly System.Diagnostics.Stopwatch _hoverClock=System.Diagnostics.Stopwatch.StartNew();
    private void ConfigureItemAutomation()
    {
        if(System.Windows.Application.Current is App {IsStartupCheck:true})return;
        ConfigureInspectionTimer();
        _hoverTimer.Stop();_hoverTimer.Tick-=HoverTimer_Tick;_hoverTimer.Tick+=HoverTimer_Tick;_hoverPolicy.Reset();
        if(_hoverWaitingAt.HasValue)ClearBusyItemFeedback(_settings.AutoItemLookup?"Ready · hover over an item":"Item lookup paused");
        if(_settings.AutoItemLookup&&_settings.AutoHoverScan)_hoverTimer.Start();
        if(_settings.AutoItemLookup&&_settings.ItemDetectionMode!=1)_ = PreparePriceImagesAsync();
        if(_settings.AutoItemLookup && System.Windows.Application.Current is not App {IsStartupCheck:true} && _itemClicks is null)
        {
            try{_itemClicks=new ItemClickListener(Dispatcher,OnItemClick);}
            catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex)){ItemLookupState.Text="Click lookup unavailable; use your item shortcut. "+ex.GetBaseException().Message;}
        }
        if(!_settings.AutoItemLookup){_itemClicks?.Dispose();_itemClicks=null;_pendingItemClick?.Cancel();_itemRunning?.Cancel();}
        if(!_settings.AutoItemLookup||_settings.ItemOverlayMode==1)_itemCard?.Dismiss();
        if(_settings.ItemOverlayMode is 1 or 2)EnsureItemPanel();
        else{_itemPanel?.Close();_itemPanel=null;}
        _itemPanel?.SetLocked(_settings.ItemPanelLocked);
    }
    private void AutoHover_Changed(object sender,RoutedEventArgs e)
    {
        if(!_formReady||_settings.AutoHoverScan==(AutoHoverBox.IsChecked==true))return;
        _settings.AutoHoverScan=AutoHoverBox.IsChecked==true;_settings.Save();ConfigureItemAutomation();RefreshValueHome();
    }
    private async void HoverTimer_Tick(object? sender,EventArgs e)
    {
        var cursor=System.Windows.Forms.Cursor.Position;
        bool canHover=ItemClickListener.CursorVisible&&ItemClickListener.IsTarkovWindow(Native.GetForegroundWindow());
        if(_itemCard is {IsVisible:true,ScanState:PriceScanState.Succeeded} card&&(!canHover||!card.IsAt(cursor)))card.Dismiss();
        if(_hoverWaitingAt is {} waiting&&(!canHover||!HoverLookupPolicy.SamePlace(waiting,cursor)))ClearBusyItemFeedback("Ready · hover over an item");
        if(_hoverScanAnchor is {} anchor&&_itemRunning is not null&&(!canHover||!HoverLookupPolicy.SamePlace(anchor,cursor)))
        {_itemRunning.Cancel();return;}
        if(_closing||_updating||_updatePromptOpen||_running is not null||_itemRunning is not null||_pendingItemClick is not null||_scanCountdown is not null)return;
        if(!canHover)
        {_hoverPolicy.Reset();return;}
        if(!await _itemGate.WaitAsync(0))return;
        if(!_hoverPolicy.ShouldLookup(cursor,_hoverClock.Elapsed)){_itemGate.Release();return;}
        var confirmedBefore=_lastConfirmedItemAt;
        _hoverScanAnchor=cursor;
        try {await LookupItemCoreAsync(cursor,true,_dataLifetime.Token,hoverPoll:true,tooltipOnly:_hoverPolicy.Attempt<3&&_settings.ItemDetectionMode!=2);}
        catch(OperationCanceledException){}
        catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)){FailureDiagnostics.TryWrite(App.ErrorLogPath,"Automatic hover lookup",error);}
        finally
        {
            _hoverScanAnchor=null;
            if(_hoverLookupCancelled)_hoverPolicy.CancelAttempt();
            else if(HoverLookupPolicy.SamePlace(cursor,System.Windows.Forms.Cursor.Position))_hoverPolicy.Complete(_lastConfirmedItemAt>confirmedBefore);
            _itemGate.Release();
        }
    }
    private void OnItemClick(System.Drawing.Point cursor,nint window,bool shift)
    {
        if(_closing||!_settings.AutoItemLookup||_updating||_updatePromptOpen||_running is not null||_scanCountdown is not null||_kappaScan is not null||!ItemClickListener.IsTarkovWindow(window)||!ItemClickListener.CursorVisible)return;
        if(_settings.ItemClickRequiresShift&&!shift)return;
        if(_itemCard is {ScanState:PriceScanState.Succeeded} card&&!card.IsAt(cursor))card.Dismiss();
        _pendingItemClick?.Cancel();_itemRunning?.Cancel();
        _pendingItemClick=CancellationTokenSource.CreateLinkedTokenSource(_dataLifetime.Token);
        _=AfterItemClickAsync(cursor,window,_pendingItemClick);
    }
    private async Task AfterItemClickAsync(System.Drawing.Point cursor,nint window,CancellationTokenSource pending)
    {
        try
        {
            if(Native.GetForegroundWindow()!=window)return;
            // Freeze the clicked inventory immediately. Coalescing must not replace it
            // with a later frame after a tooltip, context menu or Inspect has opened.
            using var clickedFrame=ItemCapture.AroundCursor(window,cursor);
            if(clickedFrame is null)return;
            await Task.Delay(450,pending.Token);
            if(_closing||_running is not null||_scanCountdown is not null||_updating||_updatePromptOpen||Native.GetForegroundWindow()!=window)return;
            await _itemGate.WaitAsync(pending.Token);
            try{if(Native.GetForegroundWindow()==window)await LookupItemCoreAsync(cursor,true,pending.Token,clickFrame:clickedFrame);}
            finally{_itemGate.Release();}
        }
        catch(OperationCanceledException){}
        catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex)){if(!_closing)ItemLookupState.Text="Click lookup unavailable: "+ex.GetBaseException().Message;}
        finally{if(ReferenceEquals(_pendingItemClick,pending))_pendingItemClick=null;pending.Dispose();}
    }
    private void EnsureItemPanel()
    {
        if(_itemPanel is not null)return;
        _itemPanel=new ItemPricePanel(_settings.ItemPanelLocked,(x,y)=>
        {
            _settings.ItemPanelX=x;_settings.ItemPanelY=y;
            try{_settings.Save();}catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex)){ItemLookupState.Text="Could not save panel position.";}
        },_settings.ItemOverlayBackdrop,_settings.ItemOverlayTextSize);
        _itemPanel.SetAppearance(_settings.ItemOverlayBackdrop,_settings.ItemOverlayTextSize,_settings.ItemOverlayMotion);
        _itemPanel.SetValueThresholds(_settings.ValueThresholds);
        _itemPanel.Closed+=(_,_)=>_itemPanel=null;
        _itemPanel.Opacity=Math.Clamp(_settings.PinnedPriceOpacity,0,1);_itemPanel.Show();_itemPanel.Place(_settings.ItemPanelX,_settings.ItemPanelY);
    }
    private void ResetItemPanel_Click(object sender,RoutedEventArgs e)
    {
        _settings.ItemPanelX=null;_settings.ItemPanelY=null;_itemPanel?.Place(null,null);
        try{_settings.Save();}catch(Exception ex) when(FailureDiagnostics.IsRecoverable(ex)){ItemLookupState.Text="Could not save panel position.";}
    }
}
