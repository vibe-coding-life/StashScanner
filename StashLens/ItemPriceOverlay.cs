using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using StashLens.Models;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

// The monitor host keeps the native DPI and click-through placement of the price box.
internal sealed class ItemPriceOverlay : Window
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Canvas _canvas = new() { IsHitTestVisible = false };
    private readonly Border _box;
    private readonly TextBlock _kappaNotice = new()
    {
        Text = AppTheme.KappaNeededNotice, Foreground = AppTheme.KappaAccent,
        FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center,
        Margin = new Thickness(7, 3, 7, 0), Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _price = new()
    {
        Margin = new Thickness(7, 3, 7, 3), FontWeight = FontWeights.Bold,
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
    };
    private readonly PriceStatusEdges _edges;
    private System.Drawing.Rectangle _monitor;
    private System.Drawing.Point _cursor;
    private ItemQuote? _quote;
    private ItemValueThresholds _thresholds = ItemValueThresholds.Default;
    internal PriceScanState ScanState => _edges.State;

    internal ItemPriceOverlay()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        IsHitTestVisible = false;
        AppTheme.Apply(this);
        Background = Brushes.Transparent;
        var content = new StackPanel();
        content.Children.Add(_kappaNotice);
        content.Children.Add(_price);
        _edges = new PriceStatusEdges(content);
        _box = new Border
        {
            MinWidth = 38, MinHeight = 25, Background = new SolidColorBrush(Color.FromRgb(52, 52, 52)),
            BorderBrush = Brushes.Black, BorderThickness = new Thickness(1), Child = _edges
        };
        _canvas.Children.Add(_box);
        Content = _canvas;

        SourceInitialized += (_, _) =>
        {
            nint handle = new WindowInteropHelper(this).Handle;
            Native.SetExtendedStyle(handle, new(Native.GetExtendedStyle(handle).ToInt64()
                | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
            HwndSource.FromHwnd(handle)?.AddHook(HitTest);
            PlaceOnMonitor();
            PlaceBox();
        };
        _timer.Tick += (_, _) => Dismiss();
        Closed += (_, _) => _timer.Stop();
    }

    internal void SetAppearance(double seconds, double textSize, ItemOverlayAnimation motion)
    {
        _timer.Interval = TimeSpan.FromSeconds(seconds);
        _price.FontSize = double.IsFinite(textSize) ? Math.Clamp(textSize, 11, 24) : 14;
        _kappaNotice.FontSize = Math.Max(11, _price.FontSize - 2);
        _edges.SetMotion(motion);
        if (IsVisible) PlaceBox();
    }

    internal void ShowFeedback(System.Drawing.Rectangle monitor, System.Drawing.Point cursor, ItemQuote? quote,
        PriceScanState state, bool kappaNeeded = false)
    {
        bool monitorChanged = monitor != _monitor;
        _monitor = monitor;
        _cursor = cursor;
        int? price = quote is null ? null : ItemValueBands.DisplayedPrice(quote);
        _price.Text = price is int value ? $"{value:N0} ₽" : "";
        _kappaNotice.Visibility = kappaNeeded ? Visibility.Visible : Visibility.Collapsed;
        _box.BorderBrush = kappaNeeded ? AppTheme.KappaAccent : Brushes.Black;
        _quote = quote;
        if (quote is not null) _price.Foreground = PriceStatusEdges.ValueBrush(ItemValueBands.Classify(quote, _thresholds));
        _edges.SetState(state);
        if (new WindowInteropHelper(this).Handle != 0)
        {
            if (monitorChanged) PlaceOnMonitor();
            PlaceBox();
        }
        if (!IsVisible) Show();
        RefreshLifetime();
    }

    internal bool IsAt(System.Drawing.Point cursor) => HoverLookupPolicy.SamePlace(_cursor, cursor);

    internal void SetValueThresholds(ItemValueThresholds thresholds)
    {
        _thresholds = thresholds;
        if (_quote is { } quote) _price.Foreground = PriceStatusEdges.ValueBrush(ItemValueBands.Classify(quote, thresholds));
    }

    internal void RefreshLifetime()
    {
        _timer.Stop();
        if (IsVisible && ScanState is PriceScanState.Succeeded or PriceScanState.Failed) _timer.Start();
    }

    internal void Dismiss()
    {
        _timer.Stop();
        _edges.SetState(PriceScanState.Idle);
        _quote = null;
        _price.Text = "";
        _kappaNotice.Visibility = Visibility.Collapsed;
        _box.BorderBrush = Brushes.Black;
        if (IsVisible) Hide();
    }

    private void PlaceOnMonitor()
    {
        nint handle = new WindowInteropHelper(this).Handle;
        Native.SetWindowPos(handle, Native.HWND_TOPMOST, _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height, Native.SWP_NOACTIVATE);
        double scale = DipPerPixel(handle);
        Width = _canvas.Width = _monitor.Width * scale;
        Height = _canvas.Height = _monitor.Height * scale;
        Native.SetWindowPos(handle, Native.HWND_TOPMOST, _monitor.X, _monitor.Y, _monitor.Width, _monitor.Height, Native.SWP_NOACTIVATE);
    }

    private void PlaceBox()
    {
        double scale = DipPerPixel(new WindowInteropHelper(this).Handle);
        _box.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var size = _box.DesiredSize;
        Canvas.SetLeft(_box, Math.Clamp((_cursor.X - _monitor.X + 24) * scale, 8, Math.Max(8, Width - size.Width - 8)));
        Canvas.SetTop(_box, Math.Clamp((_cursor.Y - _monitor.Y) * scale - size.Height - 16, 8, Math.Max(8, Height - size.Height - 8)));
    }

    private static double DipPerPixel(nint handle)
    {
        uint dpi = Native.GetDpiForWindow(handle);
        return dpi == 0 ? 1 : 96d / dpi;
    }

    private static nint HitTest(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message != Native.WM_NCHITTEST) return 0;
        handled = true;
        return Native.HTTRANSPARENT;
    }
}
