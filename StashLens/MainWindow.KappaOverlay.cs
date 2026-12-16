using System.Windows;
using StashLens.Services;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace StashLens;

public partial class MainWindow
{
    private const int KappaOverlayHotkeyId = 0x51A7;
    private const string KappaOverlayShortcutUnavailable = "Ctrl+F9 is unavailable. Use Show overlay.";
    private bool _kappaOverlayKeyRegistered;
    private KappaChecklistOverlay? _kappaOverlay;

    private void KappaOverlayShortcut_Click(object sender, RoutedEventArgs e)
    {
        bool previous = _settings.KappaOverlayShortcut;
        _settings.KappaOverlayShortcut = KappaOverlayShortcutBox.IsChecked == true;
        try
        {
            _settings.Save();
            RegisterKappaOverlayHotkey();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _settings.KappaOverlayShortcut = previous;
            KappaOverlayShortcutBox.IsChecked = previous;
            KappaScanStatus.Text = "Could not save the Kappa overlay shortcut.";
        }
    }

    private void RegisterKappaOverlayHotkey()
    {
        ReleaseKappaOverlayHotkey();
        if (KappaScanStatus.Text == KappaOverlayShortcutUnavailable) KappaScanStatus.Text = "";
        if (!_settings.KappaOverlayShortcut || _handle == 0 || Application.Current is App { IsStartupCheck: true }) return;
        _kappaOverlayKeyRegistered = Native.RegisterHotKey(_handle, KappaOverlayHotkeyId,
            Native.MOD_CONTROL | Native.MOD_NOREPEAT, Native.KeyCode("F9"));
        if (!_kappaOverlayKeyRegistered)
            KappaScanStatus.Text = KappaOverlayShortcutUnavailable;
    }

    private void ReleaseKappaOverlayHotkey()
    {
        if (!_kappaOverlayKeyRegistered) return;
        Native.UnregisterHotKey(_handle, KappaOverlayHotkeyId);
        _kappaOverlayKeyRegistered = false;
    }

    private void ToggleKappaOverlay_Click(object sender, RoutedEventArgs e) => ToggleKappaOverlay();
    private void MoveKappaOverlay_Click(object sender, RoutedEventArgs e) => ShowKappaOverlay(moving: true);

    private void ToggleKappaOverlay()
    {
        if (_kappaOverlay is { IsVisible: true }) HideKappaOverlay();
        else ShowKappaOverlay(moving: false);
    }

    private void ShowKappaOverlay(bool moving)
    {
        if (_collectorProgress is null || _closing || _updating || _updatePromptOpen) return;
        if (_kappaOverlay is null)
        {
            _kappaOverlay = new KappaChecklistOverlay(SaveKappaOverlayPosition);
            _kappaOverlay.Closed += (_, _) => { _kappaOverlay = null; KappaOverlayButton.Content = "Show overlay"; };
        }
        RefreshKappaOverlayAppearance();
        RefreshKappaOverlay();
        if (!_kappaOverlay.IsVisible)
        {
            int? x = _settings.KappaOverlayX, y = _settings.KappaOverlayY;
            var screen = x is int left && y is int top
                ? Forms.Screen.FromPoint(new Drawing.Point(left, top))
                : KappaDefaultScreen();
            _kappaOverlay.ShowAt(screen.WorkingArea, x, y);
        }
        _kappaOverlay.SetMoving(moving);
        if (moving) _kappaOverlay.Activate();
        KappaOverlayButton.Content = "Hide overlay";
    }

    private static Forms.Screen KappaDefaultScreen()
    {
        nint game = ItemCapture.FindVisibleTarkovWindow();
        return game != 0 ? Forms.Screen.FromHandle(game) : Forms.Screen.FromPoint(Forms.Cursor.Position);
    }

    private void HideKappaOverlay()
    {
        _kappaOverlay?.SetMoving(false);
        _kappaOverlay?.Hide();
        KappaOverlayButton.Content = "Show overlay";
    }

    private void RefreshKappaOverlay()
    {
        if (_kappaOverlay is not { } overlay) return;
        if (_collectorProgress is null) { HideKappaOverlay(); return; }
        var remaining = KappaItems.Items.OfType<CollectorRow>().Where(row => !row.IsFound)
            .Select(row => (row.DisplayName, row.NeedsCheck)).ToArray();
        overlay.SetItems(_settings.KappaPve, remaining);
    }

    private void RefreshKappaOverlayAppearance() =>
        _kappaOverlay?.SetAppearance(_settings.ItemOverlayBackdrop, _settings.ItemOverlayTextSize, _settings.PinnedPriceOpacity);

    private void SaveKappaOverlayPosition(int x, int y)
    {
        _settings.KappaOverlayX = x;
        _settings.KappaOverlayY = y;
        try { _settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            KappaScanStatus.Text = "Could not save the Kappa overlay position.";
        }
    }
}
