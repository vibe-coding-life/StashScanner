using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using StashLens.Recognition;
using StashLens.Services;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace StashLens;

internal sealed class KappaChecklistOverlay : Window
{
    private const double MinimumHeight = 26;
    private const double MaximumWidth = 640;
    private const double SidePadding = 8;
    private const double VerticalPadding = 3;
    private const double AccentWidth = 3;
    private const double ScrollSpeed = 28;
    private readonly TextBlock _heading = new()
    {
        FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(0, 0, 10, 0)
    };
    private readonly TextBlock _moveHint = new()
    {
        Text = "Drag to position", VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed
    };
    private readonly TextBlock _names = new() { TextWrapping = TextWrapping.NoWrap, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _repeatedNames = new()
    {
        TextWrapping = TextWrapping.NoWrap, FontWeight = FontWeights.SemiBold, Visibility = Visibility.Collapsed
    };
    private readonly StackPanel _track = new()
    {
        Orientation = Orientation.Horizontal
    };
    private readonly Canvas _viewport = new() { ClipToBounds = true };
    private readonly TranslateTransform _offset = new();
    private readonly Border _strip;
    private (string Name, bool NeedsCheck)[] _items = [];
    private double _scrollDistance;
    private readonly Action<int, int> _moved;
    private nint Handle => new WindowInteropHelper(this).Handle;
    internal static Brush ItemNameBrush(bool needsCheck) =>
        PriceStatusEdges.ValueBrush(needsCheck ? ItemValueBand.Medium : ItemValueBand.Low);

    internal KappaChecklistOverlay(Action<int, int> moved)
    {
        _moved = moved;
        Title = $"{AppBranding.DisplayName} Kappa checklist";
        Width = MaximumWidth;
        Height = MinimumHeight;
        WindowStartupLocation = WindowStartupLocation.Manual;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        AppTheme.Apply(this);
        Background = Brushes.Transparent;
        _heading.Foreground = AppTheme.KappaAccent;
        _moveHint.Foreground = AppTheme.OverlayMuted;
        // The canvas clips the viewport and measures the moving text at its full width.
        _track.RenderTransform = _offset;
        _track.Children.Add(_names);
        _track.Children.Add(_repeatedNames);
        _viewport.Children.Add(_track);

        var strip = new Grid();
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        strip.ColumnDefinitions.Add(new ColumnDefinition());
        strip.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_viewport, 1);
        Grid.SetColumn(_moveHint, 2);
        strip.Children.Add(_heading);
        strip.Children.Add(_viewport);
        strip.Children.Add(_moveHint);
        _strip = new Border
        {
            BorderBrush = AppTheme.KappaAccent, BorderThickness = new Thickness(AccentWidth, 0, 0, 0),
            Padding = new Thickness(SidePadding, VerticalPadding, SidePadding, VerticalPadding),
            Effect = AppTheme.CreateOverlayShadow(), Child = strip
        };
        TextElement.SetFontFamily(_strip, AppTheme.OverlayFont);
        TextElement.SetForeground(_strip, Brushes.White);
        Content = _strip;
        IsVisibleChanged += (_, _) => UpdateScroll();
        SourceInitialized += (_, _) => SetMoving(false);
        Deactivated += (_, _) => SetMoving(false);
        MouseLeftButtonDown += DragOverlay;
    }

    internal void SetAppearance(double backdrop, double textSize, double opacity)
    {
        _strip.Background = AppTheme.OverlayBackground(backdrop);
        Opacity = double.IsFinite(opacity) ? Math.Clamp(opacity, 0, 1) : 1;
        double size = AppTheme.OverlayTextSize(textSize);
        if (_names.FontSize == size && _heading.FontSize == size) return;
        _heading.FontSize = _names.FontSize = _repeatedNames.FontSize = _moveHint.FontSize = size;
        KeepInView();
    }

    internal void SetItems(bool pve, (string Name, bool NeedsCheck)[] remaining)
    {
        string summary = $"Kappa · {(pve ? "PvE" : "PvP")} · {remaining.Length} left";
        if (_heading.Text == summary && _items.SequenceEqual(remaining)) return;
        _items = remaining;
        _heading.Text = summary;
        WriteNames(_names);
        WriteNames(_repeatedNames);
        _repeatedNames.Visibility = remaining.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        KeepInView();

        void WriteNames(TextBlock line)
        {
            line.Inlines.Clear();
            if (remaining.Length == 0)
            {
                line.Inlines.Add(new Run("Checklist complete"));
                return;
            }
            line.Inlines.Add(new Run("  │ Start │  ") { Foreground = AppTheme.KappaAccent, FontWeight = FontWeights.SemiBold });
            for (int i = 0; i < remaining.Length; i++)
            {
                var (name, check) = remaining[i];
                if (i > 0) line.Inlines.Add(new Run("  ·  ") { Foreground = AppTheme.OverlayMuted });
                line.Inlines.Add(new Run(name) { Foreground = ItemNameBrush(check) });
            }
        }
    }

    internal void ShowAt(Drawing.Rectangle area, int? x, int? y)
    {
        new WindowInteropHelper(this).EnsureHandle();
        // Determine the DPI on the target display before laying out the strip.
        MoveNative(area.Left, area.Top);
        FitToArea(area);
        Show();
        UpdateLayout();
        ClampToArea(area, x, y);
    }

    internal void SetMoving(bool moving)
    {
        _moveHint.Visibility = moving ? Visibility.Visible : Visibility.Collapsed;
        IsHitTestVisible = moving;
        Cursor = moving ? Cursors.SizeAll : null;
        var handle = Handle;
        if (handle == 0) return;
        long style = Native.GetExtendedStyle(handle).ToInt64() | Native.WS_EX_TOOLWINDOW;
        const long clickThrough = Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE;
        Native.SetExtendedStyle(handle, new nint(moving ? style & ~clickThrough : style | clickThrough));
        KeepInView();
    }

    private void DragOverlay(object sender, MouseButtonEventArgs e)
    {
        if (!IsHitTestVisible || e.ChangedButton != MouseButton.Left || e.LeftButton != MouseButtonState.Pressed) return;
        e.Handled = true;
        try { DragMove(); }
        catch (InvalidOperationException) { return; }
        finally { SetMoving(false); }
        if (Native.TryGetWindowBounds(Handle, out var bounds)) _moved(bounds.Left, bounds.Top);
    }

    private void KeepInView()
    {
        if (!IsVisible || !Native.TryGetWindowBounds(Handle, out var bounds)) return;
        var area = Forms.Screen.FromPoint(bounds.Location).WorkingArea;
        FitToArea(area);
        UpdateLayout();
        ClampToArea(area, bounds.Left, bounds.Top);
        UpdateScroll();
    }

    private void FitToArea(Drawing.Rectangle area)
    {
        uint dpi = Native.GetDpiForWindow(Handle);
        double factor = dpi == 0 ? 1 : dpi / 96d;
        MaxWidth = Math.Max(1, area.Width / factor - 16);
        MaxHeight = Math.Max(1, area.Height / factor - 16);
        var unconstrained = new Size(double.PositiveInfinity, double.PositiveInfinity);
        _heading.Measure(unconstrained);
        _names.Measure(unconstrained);
        _moveHint.Measure(unconstrained);
        double desired = AccentWidth + 2 * SidePadding + _heading.DesiredSize.Width
            + _names.DesiredSize.Width + _moveHint.DesiredSize.Width;
        Width = Math.Min(Math.Min(desired, MaximumWidth), MaxWidth);
        double lineHeight = Math.Max(_heading.DesiredSize.Height, _names.DesiredSize.Height);
        Height = Math.Max(MinimumHeight, Math.Ceiling(lineHeight + 2 * VerticalPadding));
        Canvas.SetTop(_track, Math.Max(0, (Height - 2 * VerticalPadding - _names.DesiredSize.Height) / 2));
    }

    private void UpdateScroll()
    {
        double distance = IsVisible && _items.Length > 0 ? _names.DesiredSize.Width : 0;
        if (distance == _scrollDistance) return;

        _scrollDistance = distance;
        _offset.BeginAnimation(TranslateTransform.XProperty, null);
        _offset.X = 0;
        if (distance > 0)
        {
            var slide = new DoubleAnimation(0, -distance, TimeSpan.FromSeconds(distance / ScrollSpeed))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            _offset.BeginAnimation(TranslateTransform.XProperty, slide);
        }
    }

    private void ClampToArea(Drawing.Rectangle area, int? x, int? y)
    {
        if (!Native.TryGetWindowBounds(Handle, out var bounds)) return;
        int left = Math.Clamp(x ?? area.Left + (area.Width - bounds.Width) / 2, area.Left, Math.Max(area.Left, area.Right - bounds.Width));
        int top = Math.Clamp(y ?? area.Top + 8, area.Top, Math.Max(area.Top, area.Bottom - bounds.Height));
        MoveNative(left, top);
    }

    private void MoveNative(int x, int y)
        => Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
}
