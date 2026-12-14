using System.Diagnostics;
using System.Net.Http;
using System.Windows;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private bool _updating, _checkingUpdate, _updatePromptOpen;

    private async void CheckUpdate_Click(object sender, RoutedEventArgs e) => await CheckUpdateAsync();

    private static HttpClient UpdateClient(TimeSpan timeout)
        => new(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = timeout };

    private async Task CheckUpdateAsync()
    {
        if (_checkingUpdate || _updating || _updatePromptOpen || _closing) return;
        _checkingUpdate = true;
        CheckUpdateButton.IsEnabled = false;
        UpdateState.Text = "Checking StashScanner.com for updates…";
        var state = new AppUpdateState(DataFolder, AppBranding.BuildVersion);
        var release = state.LoadOffer();
        try
        {
            var limit = TimeSpan.FromSeconds(8);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_dataLifetime.Token);
            timeout.CancelAfter(limit);
            using var client = UpdateClient(limit);
            release = await AppUpdates.CheckWebsiteAsync(client, AppBranding.BuildVersion, timeout.Token);
            state.RememberOffer(release);
            if (!_closing)
                UpdateState.Text = release is null ? $"You have the latest version ({AppBranding.BuildVersion})."
                    : $"Version {release.Version} is available.";
        }
        catch (Exception error) when (error is OperationCanceledException || FailureDiagnostics.IsRecoverable(error))
        {
            if (!_closing) UpdateState.Text = release is null ? "Update check unavailable. Try again later."
                : $"Version {release.Version} was available at the last successful check.";
        }
        finally
        {
            _checkingUpdate = false;
            if (!_closing) CheckUpdateButton.IsEnabled = true;
        }

        if (_closing || release is null) return;
        _updatePromptOpen = true;
        _scanCountdown?.Cancel();
        _kappaScan?.Cancel();
        _itemRunning?.Cancel();
        _pendingItemClick?.Cancel();
        HideOverlay();
        HideKappaOverlay();
        try
        {
            var dialog = new AppUpdateWindow(release, state, (status, progress) => InstallUpdateAsync(release, status, progress))
                { Owner = this };
            if (dialog.ShowDialog() != true && !_closing) Close();
        }
        finally { _updatePromptOpen = false; }
    }

    private async Task<bool> InstallUpdateAsync(AppRelease release, Action<string> status, IProgress<double> progress)
    {
        _updating = true;
        bool releasedKeys = false, handoff = false;
        Process? replacement = null;
        try
        {
            using var installation = AppUpdates.LockInstallation(DataFolder);
            var limit = TimeSpan.FromMinutes(5);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_dataLifetime.Token);
            timeout.CancelAfter(limit);
            using var client = UpdateClient(limit);
            status("Downloading the update…");
            var installed = await AppUpdates.DownloadAsync(client, release, DataFolder, AppBranding.BuildVersion,
                timeout.Token, progress);
            string exe = AppUpdates.Executable(DataFolder, installed);
            status("Checking the downloaded app…");
            await AppUpdates.PreflightAsync(DataFolder, installed, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            releasedKeys = _registered || _itemRegistered || _kappaOverlayKeyRegistered;
            if (_registered) { Native.UnregisterHotKey(_handle, Native.HOTKEY_ID); _registered = false; }
            if (_itemRegistered) { Native.UnregisterHotKey(_handle, ItemHotkeyId); _itemRegistered = false; }
            ReleaseKappaOverlayHotkey();
            status("Opening the updated app…");
            replacement = Process.Start(new ProcessStartInfo(exe)
                { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe)! })
                ?? throw new IOException("Could not open the updated app.");
            await Task.Delay(1800, timeout.Token);
            if (replacement.HasExited) throw new IOException("The updated app closed during startup.");
            AppUpdates.Activate(DataFolder, installed);
            handoff = true;
            return true;
        }
        catch (Exception error) when (error is OperationCanceledException || FailureDiagnostics.IsRecoverable(error))
        {
            if (!_closing) status("Update could not finish. " + error.GetBaseException().Message);
            return false;
        }
        finally
        {
            if (!handoff && replacement is not null)
            {
                try { if (!replacement.HasExited) replacement.Kill(true); }
                catch (Exception error) when (FailureDiagnostics.IsRecoverable(error)) { }
            }
            replacement?.Dispose();
            if (!handoff && releasedKeys && !_closing) TryRegisterHotkey();
            _updating = false;
        }
    }
}
