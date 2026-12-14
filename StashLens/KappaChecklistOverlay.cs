using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using StashLens.Services;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace StashLens;

internal sealed class KappaChecklistOverlay : Window
{
    private const double PanelWidth = 490;
    private readonly TextBlock _heading = new() { FontWeight = FontWeights.Bold, FontSize = 18 };
    private readonly TextBlock _moveHint = new() { Text = "Drag to position", FontSize = 14, Visibility = Visibility.Collapsed };
    private readonly TextBlock _left = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBlock _right = new() { FontSize = 16, TextWrapping = TextWrapping.Wrap };
    private readonly Action<int, int> _moved;
    private nint Handle => new WindowInteropHelper(this).Handle;

    internal KappaChecklistOverlay(Action<int, int> moved)
    {
        _moved = moved;
        Title = $"{AppBranding.DisplayName} Kappa checklist";
        Width = PanelWidth;
        SizeToContent = SizeToContent.Height;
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
        _moveHint.Foreground = AppTheme.Muted;
        var columns = new Grid { Margin = new Thickness(0, 7, 0, 0) };
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        columns.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(_right, 1);
        columns.Children.Add(_left);
        columns.Children.Add(_right);
        var content = new StackPanel();
        content.Children.Add(_heading);
        content.Children.Add(_moveHint);
        content.Children.Add(columns);
        Content = new Viewbox
        {
            StretchDirection = StretchDirection.DownOnly,
            Child = new Border
            {
                Width = PanelWidth, Background = new SolidColorBrush(Color.FromArgb(238, 22, 27, 23)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(111, 122, 105)),
                BorderThickness = new Thickness(1), Padding = new Thickness(12, 8, 12, 10), Child = content
            }
        };
        SourceInitialized += (_, _) => SetMoving(false);
        Deactivated += (_, _) => SetMoving(false);
        MouseLeftButtonDown += DragOverlay;
    }

    internal void SetItems(bool pve, (string Name, bool NeedsCheck)[] remaining)
    {
        _heading.Text = $"Kappa · {(pve ? "PvE" : "PvP")} · {remaining.Length} remaining";
        _left.Inlines.Clear();
        _right.Inlines.Clear();
        if (remaining.Length == 0) _left.Inlines.Add(new Run("Checklist complete") { Foreground = AppTheme.Mist });
        int leftCount = (remaining.Length + 1) / 2;
        for (int i = 0; i < remaining.Length; i++)
        {
            var column = i < leftCount ? _left : _right;
            if (column.Inlines.Count > 0) column.Inlines.Add(new LineBreak());
            var (name, check) = remaining[i];
            column.Inlines.Add(new Run(name) { Foreground = AppTheme.KappaItemBrush(check) });
        }
        KeepInView();
    }

    internal void ShowAt(Drawing.Rectangle area, int? x, int? y)
    {
        new WindowInteropHelper(this).EnsureHandle();
        // Determine the DPI on the target display before laying out the list.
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
    }

    private void FitToArea(Drawing.Rectangle area)
    {
        uint dpi = Native.GetDpiForWindow(Handle);
        double factor = dpi == 0 ? 1 : dpi / 96d;
        MaxWidth = Math.Max(1, area.Width / factor - 16);
        MaxHeight = Math.Max(1, area.Height / factor - 16);
        Width = Math.Min(PanelWidth, MaxWidth);
    }

    private void ClampToArea(Drawing.Rectangle area, int? x, int? y)
    {
        if (!Native.TryGetWindowBounds(Handle, out var bounds)) return;
        int left = Math.Clamp(x ?? area.Right - bounds.Width - 18, area.Left, Math.Max(area.Left, area.Right - bounds.Width));
        int top = Math.Clamp(y ?? area.Top + 30, area.Top, Math.Max(area.Top, area.Bottom - bounds.Height));
        MoveNative(left, top);
    }

    private void MoveNative(int x, int y)
        => Native.SetWindowPos(Handle, Native.HWND_TOPMOST, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
}
