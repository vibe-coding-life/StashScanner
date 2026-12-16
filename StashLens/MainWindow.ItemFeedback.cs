using System.Windows;
using StashLens.Recognition;

namespace StashLens;

public partial class MainWindow
{
    private static readonly TimeSpan KappaPingCooldown = TimeSpan.FromSeconds(8);
    private readonly Dictionary<(bool Pve, string Id), TimeSpan> _lastKappaPing = new();
    private System.Media.SoundPlayer? _kappaSound;
    private System.Drawing.Point? _hoverWaitingAt;

    private PriceTextView ValueQuoteView()
    {
        if (ValueQuoteContent.Content is PriceTextView view) return view;
        view = new PriceTextView(null, "No item selected. Click an item in Tarkov or open Inspect.",
            0, _settings.ItemOverlayTextSize, _settings.ItemOverlayMotion);
        view.SetValueThresholds(_settings.ValueThresholds);
        ValueQuoteContent.Content = view;
        return view;
    }

    private void ShowItemFeedback(System.Drawing.Rectangle monitor, System.Drawing.Point cursor, ItemQuote? quote,
        string text, PriceScanState state, bool fromHover = false)
    {
        _hoverWaitingAt = state == PriceScanState.Waiting ? cursor : null;
        bool kappaNeeded = fromHover && state == PriceScanState.Succeeded && quote is not null
            && _collectorProgress?.NeedsItem(quote.Id, _collectorIds) == true;
        var view = ValueQuoteView();
        if (quote is null) view.SetMessage(text, state);
        else view.SetQuote(quote, kappaNeeded);
        UpdateItemFeedbackText(quote is null ? text : "Identified: " + quote.Name);

        if (_settings.ItemOverlayMode is 1 or 2)
        {
            EnsureItemPanel();
            if (quote is null) _itemPanel?.UpdateStatus(text, state);
            else _itemPanel?.UpdateQuote(quote, kappaNeeded);
        }
        if (_settings.ItemOverlayMode != 1)
        {
            if (_itemCard is null)
            {
                var card = new ItemPriceOverlay { Opacity = Math.Clamp(_settings.CursorPriceOpacity, 0, 1) };
                card.SetAppearance(_settings.ItemPriceSeconds, _settings.ItemOverlayTextSize, _settings.ItemOverlayMotion);
                card.SetValueThresholds(_settings.ValueThresholds);
                card.Closed += (_, _) => { if (ReferenceEquals(_itemCard, card)) _itemCard = null; };
                _itemCard = card;
            }
            _itemCard.ShowFeedback(monitor, cursor, quote, state, kappaNeeded);
        }
        if (kappaNeeded && ShouldPingKappaItem(quote!.Id, _hoverClock.Elapsed))
            PlayKappaPing();
    }

    private bool ShouldPingKappaItem(string id, TimeSpan now)
    {
        if (!_settings.KappaHoverSound) return false;
        var key = (_settings.KappaPve, id);
        if (_lastKappaPing.TryGetValue(key, out var last) && now - last < KappaPingCooldown)
            return false;
        _lastKappaPing[key] = now;
        return true;
    }

    private void PlayKappaPing()
    {
        try
        {
            _kappaSound ??= new System.Media.SoundPlayer(new MemoryStream(CreateNotificationTone(.55, 1120)));
            _kappaSound.Play();
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            FailureDiagnostics.TryWrite(App.ErrorLogPath, "Kappa hover sound", error);
        }
    }

    private void ClearBusyItemFeedback(string text)
    {
        _hoverWaitingAt = null;
        _itemCard?.Dismiss();
        _lastDisplayedItem = null;
        UpdateItemFeedbackText(text);
        ValueQuoteView().SetMessage(text);
        _itemPanel?.UpdateStatus(text, PriceScanState.Idle);
    }

    private void UpdateItemFeedbackText(string text)
    {
        ValueStateText.Text = ItemLookupState.Text = text;
        if (_itemWindow is not null) _itemWindow.Status.Text = text;
    }

    private void RefreshItemDisplaySettings()
    {
        ValueQuoteView().SetAppearance(0, _settings.ItemOverlayTextSize, _settings.ItemOverlayMotion);
        _itemPanel?.SetAppearance(_settings.ItemOverlayBackdrop, _settings.ItemOverlayTextSize, _settings.ItemOverlayMotion);
        _itemCard?.SetAppearance(_settings.ItemPriceSeconds, _settings.ItemOverlayTextSize, _settings.ItemOverlayMotion);
        RefreshKappaOverlayAppearance();
    }
}
