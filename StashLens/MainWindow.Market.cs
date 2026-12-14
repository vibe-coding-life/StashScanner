using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using StashLens.Models;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private void RefreshTargetHelp()
    {
        bool market=_settings.ScanTarget==ScanTarget.Market;
        if(market)
        {
            ScanIntroduction.Text=$"Open the flea market or trader offers, then press {_settings.Hotkey}.";
            OverlayInstructions.Text=$"{_settings.Hotkey}: scan visible offers → hide highlights → scan again. Green: highest penetration; orange: between; red: lowest, within each calibre. Locked/unconfirmed offers are not ranked. Outlines are click-through.";
        }
        GreenLegend.Text=market?"BEST":"KEEP";RedLegend.Text=market?"LOWEST":"SELL";OrangeLegend.Text=market?"MIDDLE":"CHECK";
        GreenMeaning.Text=market?"Highest matched penetration.":"At or above your threshold.";
        RedMeaning.Text=market?"Lowest visible penetration.":"Below cutoff or SELL override.";
        OrangeMeaning.Text=market?"Between highest and lowest.":"Unconfirmed identity, not low pen.";
        ModeFootnote.Text=market?"Compare visible offers within each calibre. Ties share a colour. CHECK = unreadable identity; grey = locked or unconfirmed. Inventory cutoff/preferences do not affect market rank.":"Green: confirmed KEEP. Amber: identity needs checking. Saved preferences can override the cutoff.";
        NoAutomationText.Text=market?"No purchases made automatically.":"No items sold automatically.";
        InventoryThresholdControls.Visibility=market?Visibility.Collapsed:Visibility.Visible;
    }

    private void ScanTarget_SelectionChanged(object sender,SelectionChangedEventArgs e)
    {
        if(!_formReady) return;
        var previous=_settings.ScanTarget;
        _settings.ScanTarget=ScanTargetBox.SelectedIndex==1?ScanTarget.Market:ScanTarget.Inventory;
        try {_settings.Save();}
        catch(Exception error) when(error is IOException or UnauthorizedAccessException)
        {
            _settings.ScanTarget=previous;_formReady=false;ScanTargetBox.SelectedIndex=previous==ScanTarget.Market?1:0;_formReady=true;
            MessageBox.Show(this,error.Message,"Could not save scan mode");return;
        }
        _scanCountdown?.Cancel();HideOverlay();RefreshHotkeyHelp();UpdateScanAction();
        CurrentState.Text=$"{(_settings.ScanTarget==ScanTarget.Market?"Market offers":"Inventory")} ready · {_settings.Hotkey} starts a new scan";
    }

    private IProgress<ScanProgress> TrackMarketScan(CancellationTokenSource cts)
        =>new Progress<ScanProgress>(p=>
        {
            if(_closing || cts.IsCancellationRequested || !ReferenceEquals(_running,cts)) return;
            string text=p.Total==0?"Finding market titles…":$"Reading market names · {p.Completed} / {p.Total} OCR attempts";
            CurrentState.Text=text;SetActivity(text,p.Total==0?null:p.Completed*100d/p.Total);
        });

    private static List<AmmoHit> MarketHits(MarketScan scan)=>scan.Offers.Select(o=>new AmmoHit(o.Bounds,
        o.Item?.FullName??o.VisibleName,o.Reason,o.Band switch {MarketBand.High=>AmmoDecision.Keep,MarketBand.Low=>AmmoDecision.Sell,_=>AmmoDecision.Unknown},
        0,OverlayLabel:o.Caption,Muted:o.Availability!=MarketAvailability.PurchaseVisible)).ToList();

    private void ShowMarketOverlay()
    {
        if(_lastMarket is null) return;
        _overlay?.Close();_overlayMode=OverlayMode.RedGreenOrange;
        _overlay=new OverlayWindow(_lastBounds,MarketHits(_lastMarket));_overlay.Show();
        CurrentState.Text=$"Market · {_lastMarket.Offers.Count(o=>o.Best)} best visible · green highest / orange middle / red lowest per calibre · {_lastMarket.DataDescription} · {_settings.Hotkey} hides";
        SetActivity("Market highlights ready",100);UpdateScanAction();
    }

    private static void SaveMarketDiagnostics(MarketScan scan)
    {
        try
        {
            MarketDiagnosticHistory.Save(DataFolder,JsonSerializer.Serialize(new {ScannedAt=DateTimeOffset.UtcNow,
                Version=AppBranding.InformationalVersion,
                Mode="Market; relative penetration within visible purchasable offers of the same calibre; not price/value ranking",Scan=scan},
                new JsonSerializerOptions {WriteIndented=true}));
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException) {}
    }

    private async void MarketTestImage_Click(object sender,RoutedEventArgs e)
    {
        if(_running is not null || _scanCountdown is not null) {CurrentState.Text="Cancel the current scan before opening a screenshot.";return;}
        var dialog=new OpenFileDialog {Filter="Screenshots (*.png;*.jpg)|*.png;*.jpg;*.jpeg",Title="Test full ammunition names in market offers"};
        if(dialog.ShowDialog(this)!=true) return;
        HideOverlay();
        using var cts=new CancellationTokenSource();_running=cts;UpdateScanAction();
        var items=_activeVisualItems.Where(i=>!i.IsPack).ToArray();string description=_marketDataDescription;
        var progress=TrackMarketScan(cts);double minimumConfidence=_settings.MinimumOcrConfidence;
        try
        {
            using var capture=Capture.FromFile(dialog.FileName);
            SetActivity("Reading market offer names…");await Dispatcher.Yield(DispatcherPriority.Render);
            var scan=await Task.Run(()=>new MarketScanner().Scan(capture.Image,items,description,minimumConfidence,cts.Token,progress),cts.Token);
            cts.Token.ThrowIfCancellationRequested();SaveMarketDiagnostics(scan);
            _running=null;UpdateScanAction();SetActivity("Market screenshot complete",100);
            var summary=new ScanSummary(MarketHits(scan),scan.Offers.Count,scan.Offers.Count(o=>o.Band==MarketBand.Check));
            new ScreenshotPreviewWindow(capture,summary,
                "Market: green highest, orange between, red lowest penetration among visible purchasable offers, per calibre. Grey = locked/unconfirmed; CHECK = unresolved. "+description) {Owner=this}.ShowDialog();
        }
        catch(OperationCanceledException) {if(!_closing) {ClearActivity();CurrentState.Text="Market screenshot cancelled";}}
        catch(Exception error) {if(!_closing) {ClearActivity();MessageBox.Show(this,error.Message,"Market screenshot failed");}}
        finally {if(ReferenceEquals(_running,cts)) _running=null;if(!_closing) UpdateScanAction();}
    }
}
