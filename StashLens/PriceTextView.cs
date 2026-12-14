using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Effects;
using StashLens.Models;
using StashLens.Recognition;

namespace StashLens;

/// <summary>The detailed price strip for Item Values and the pinned panel.</summary>
internal sealed class PriceTextView : Border
{
    private static readonly Brush Muted = new SolidColorBrush(Color.FromRgb(184, 194, 189));
    private readonly TextBlock _message = Text();
    private readonly TextBlock _kappaNotice = new()
    {
        Text = AppTheme.KappaNeededNotice, Foreground = AppTheme.KappaAccent, TextWrapping = TextWrapping.Wrap,
        FontWeight = FontWeights.Bold, Margin = new Thickness(0, 0, 0, 3),
        Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _name = Text();
    private readonly TextBlock _amount = Text();
    private readonly TextBlock _band = Text();
    private readonly TextBlock _source = Text();
    private readonly TextBlock _trader = Text();
    private readonly StackPanel _quote = new();
    private ItemQuote? _item;
    private ItemValueThresholds _thresholds = ItemValueThresholds.Default;
    internal PriceStatusEdges StatusEdges { get; }
    internal PriceScanState ScanState => StatusEdges.State;
    internal static string ValueLegend(ItemValueThresholds limits) =>
        $"Per slot, red starts at ₽{limits.RedPerSlot:N0}, orange at ₽{limits.OrangePerSlot:N0} and green at ₽{limits.GreenPerSlot:N0}. Purple takes priority at ₽{limits.PurpleTotal:N0} total.";

    internal PriceTextView(ItemQuote? quote, string message, double backdrop = 0, double textSize = 14,
        ItemOverlayAnimation motion = ItemOverlayAnimation.Smooth)
    {
        Width = 240;
        BorderThickness = new Thickness(3, 0, 0, 0);
        TextElement.SetFontFamily(this, new FontFamily("Segoe UI"));
        TextElement.SetForeground(this, Brushes.White);
        Effect = new DropShadowEffect { Color = Colors.Black, BlurRadius = 3, ShadowDepth = 1, Opacity = .95 };
        _name.FontWeight = FontWeights.SemiBold;
        _amount.FontWeight = FontWeights.Bold;
        _band.VerticalAlignment = VerticalAlignment.Center;
        _source.Foreground = _trader.Foreground = Muted;
        DockPanel.SetDock(_band, Dock.Right);
        var line = new DockPanel { Margin = new Thickness(0, 5, 0, 3) };
        line.Children.Add(_band);
        line.Children.Add(_amount);
        _quote.Children.Add(_kappaNotice);
        _quote.Children.Add(_name);
        _quote.Children.Add(line);
        _quote.Children.Add(_source);
        _quote.Children.Add(_trader);

        var content = new StackPanel { Margin = new Thickness(10, 6, 8, 6) };
        content.Children.Add(_message);
        content.Children.Add(_quote);
        StatusEdges = new PriceStatusEdges(content);
        Child = StatusEdges;
        SetAppearance(backdrop, textSize, motion);
        if (quote is null) SetMessage(message);
        else SetQuote(quote);
    }

    private static TextBlock Text() => new() { TextWrapping = TextWrapping.Wrap };

    internal void SetAppearance(double backdrop, double textSize, ItemOverlayAnimation motion)
    {
        double size = double.IsFinite(textSize) ? Math.Clamp(textSize, 11, 24) : 14;
        double alpha = double.IsFinite(backdrop) ? Math.Clamp(backdrop, 0, .9) : 0;
        Background = new SolidColorBrush(Color.FromArgb((byte)Math.Round(alpha * 255), 16, 21, 19));
        _message.FontSize = _name.FontSize = size;
        _kappaNotice.FontSize = Math.Max(11, size - 1);
        _amount.FontSize = size + 7;
        _band.FontSize = Math.Max(9, size - 4);
        _source.FontSize = _trader.FontSize = Math.Max(10, size - 3);
        StatusEdges.SetMotion(motion);
    }

    internal void SetMessage(string text, PriceScanState state = PriceScanState.Idle)
    {
        _item = null;
        ToolTip = null;
        BorderBrush = Brushes.Gray;
        _kappaNotice.Visibility = Visibility.Collapsed;
        _quote.Visibility = Visibility.Collapsed;
        _message.Text = text;
        _message.Visibility = Visibility.Visible;
        StatusEdges.SetState(state);
    }

    internal void SetQuote(ItemQuote item, bool kappaNeeded = false)
    {
        _item = item;
        var band = ItemValueBands.Classify(item, _thresholds);
        var accent = PriceStatusEdges.ValueBrush(band);
        BorderBrush = kappaNeeded ? AppTheme.KappaAccent : accent;
        _band.Foreground = _amount.Foreground = accent;
        _kappaNotice.Visibility = kappaNeeded ? Visibility.Visible : Visibility.Collapsed;
        ToolTip = ItemPricesWindow.Describe(item) + "\n" + ValueLegend(_thresholds);
        _name.Text = item.Name;
        _band.Text = band switch
        {
            ItemValueBand.VeryHigh => "TOP VALUE",
            ItemValueBand.High => "HIGH VALUE",
            ItemValueBand.Medium => "MID VALUE",
            ItemValueBand.Low => "LOW VALUE",
            ItemValueBand.Neutral => "BELOW CUTOFF",
            _ => "NO QUOTE"
        };
        _amount.Text = ItemValueBands.DisplayedPrice(item) is int price ? $"{price:N0} ₽" : "Unavailable";
        _source.Text = item.Market24h.HasValue ? "24h flea estimate" : "Best trader estimate";
        string trader = item.TraderRubles is int value
            ? $"{(string.IsNullOrWhiteSpace(item.Trader) ? "Trader" : item.Trader)} {value:N0} ₽"
            : "Trader unavailable";
        string perSlot = ItemValueBands.PricePerSlot(item) is int slot ? $"{slot:N0} ₽/slot" : "No slot quote";
        _trader.Text = $"{trader}  ·  {perSlot}";
        _message.Visibility = Visibility.Collapsed;
        _quote.Visibility = Visibility.Visible;
        StatusEdges.SetState(PriceScanState.Succeeded);
    }

    internal void SetValueThresholds(ItemValueThresholds thresholds)
    {
        _thresholds = thresholds;
        if (_item is { } item) SetQuote(item, _kappaNotice.Visibility == Visibility.Visible);
    }
}
