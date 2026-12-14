using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private const int TraderSyncPassCount = 3;
    private static readonly Brush TraderSyncedBrush = new SolidColorBrush(Color.FromRgb(142, 201, 135));
    private static readonly Brush TraderPartialBrush = new SolidColorBrush(Color.FromRgb(217, 174, 99));
    private static readonly Brush TraderUnconfirmedBrush = new SolidColorBrush(Color.FromRgb(225, 96, 90));
    private IReadOnlyDictionary<string, DateTimeOffset> _syncedTraderDeadlines = new Dictionary<string, DateTimeOffset>();
    private IReadOnlyList<TraderSyncState> _screenClockStates = [];
    private bool _syncingTraders;

    private async void SyncTraderScreen_Click(object sender, RoutedEventArgs e)
    {
        if (_syncingTraders) return;
        _syncingTraders = true;
        TraderSyncButton.IsEnabled = false;
        TraderSyncProgress.Visibility = Visibility.Visible;
        var token = _dataLifetime.Token;
        bool detailed = _settings.DetailedItemDiagnostics;
        var passes = new List<(DateTimeOffset CapturedAt, IReadOnlyList<TraderSyncState> States)>(TraderSyncPassCount);
        ScreenCapture? latestCapture = null;
        TraderScreenRead? latestRead = null;
        try
        {
            for (int pass = 1; pass <= TraderSyncPassCount; pass++)
            {
                token.ThrowIfCancellationRequested();
                TraderSyncStatus.Foreground = AppTheme.Muted;
                TraderSyncStatus.Text = $"Reading trader countdowns · pass {pass} of {TraderSyncPassCount}…";
                await Dispatcher.Yield(DispatcherPriority.Render);
                token.ThrowIfCancellationRequested();
                nint game = ItemCapture.FindVisibleTarkovWindow();
                if (game == 0) break;

                ScreenCapture? capture = null;
                try
                {
                    var frame = ItemCapture.WindowMonitor(game);
                    capture = frame;
                    var read = await Task.Run(() => TraderScreenReader.Read(frame.Image, frame.CapturedAt, token, detailed), token);
                    passes.Add((frame.CapturedAt, read.States ?? []));
                    latestCapture?.Dispose();
                    latestCapture = frame;
                    latestRead = read;
                    capture = null;
                }
                catch (Exception error) when (error is not OperationCanceledException && FailureDiagnostics.IsRecoverable(error))
                {
                    FailureDiagnostics.TryWrite(App.ErrorLogPath, $"Trader sync pass {pass}", error);
                }
                finally
                {
                    capture?.Dispose();
                }
            }

            token.ThrowIfCancellationRequested();
            var result = TraderScreenSync.MergePasses(passes);
            _screenClockStates = result.States;
            ApplyTraderScreenSync(result.Timers);
            UpdateTraderSyncLabel();
            ShowTraderSyncResult(result.States.Count(state => state.Confirmed));
            TraderSyncProgress.Visibility = Visibility.Collapsed;

            if (latestCapture is { } lastFrame && latestRead is { } lastRead)
            {
                await Task.Run(() =>
                {
                    // Raw words, crops and the full-frame PNG describe this one capture.
                    var diagnostic = new
                    {
                        lastFrame.CapturedAt, lastRead.Timers, lastRead.Words, lastRead.States, lastRead.Crops,
                        Batch = new
                        {
                            RequestedPasses = TraderSyncPassCount,
                            Passes = passes.Select(p => new { p.CapturedAt, p.States }),
                            result.States, result.Timers
                        }
                    };
                    try
                    {
                        if (detailed) SaveCapturedDiagnostic("last-trader-frame", lastFrame, diagnostic);
                        Directory.CreateDirectory(DataFolder);
                        File.WriteAllText(Path.Combine(DataFolder, "last-trader-sync.json"),
                            JsonSerializer.Serialize(diagnostic, new JsonSerializerOptions { WriteIndented = true }));
                    }
                    catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
                    {
                        FailureDiagnostics.TryWrite(App.ErrorLogPath, "Save trader sync diagnostic", error);
                    }
                }, token);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            FailureDiagnostics.TryWrite(App.ErrorLogPath, "Trader sync", error);
            if (!_closing) ShowTraderSyncResult(0);
        }
        finally
        {
            latestCapture?.Dispose();
            _syncingTraders = false;
            if (!_closing)
            {
                TraderSyncButton.IsEnabled = true;
                TraderSyncProgress.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void ShowTraderSyncResult(int confirmed)
    {
        int supported = TraderWatch.Traders.Count;
        if (confirmed == supported)
        {
            TraderSyncStatus.Foreground = TraderSyncedBrush;
            TraderSyncStatus.Text = $"All {supported} traders synced.";
        }
        else if (confirmed > 0)
        {
            TraderSyncStatus.Foreground = TraderPartialBrush;
            TraderSyncStatus.Text = $"{confirmed} of {supported} traders synced. Make sure every trader and countdown is visible.";
        }
        else
        {
            TraderSyncStatus.Foreground = TraderUnconfirmedBrush;
            TraderSyncStatus.Text = "No trader times confirmed. Open Trading and make sure all trader countdowns are visible.";
        }
    }

    private void TraderChoice_Changed(object sender, SelectionChangedEventArgs e) => UpdateTraderSyncLabel();

    private void UpdateTraderSyncLabel()
    {
        if (TraderSyncedTime is null || TraderChoiceBox.SelectedItem is not TraderIdentity selected) return;

        var state = _screenClockStates.FirstOrDefault(s => s.TraderId == selected.Id);
        var now = DateTimeOffset.UtcNow;
        if (state is { Confirmed: true, Countdown: TimeSpan countdown } && countdown == TimeSpan.Zero)
        {
            TraderSyncedTime.Text = "Read from game · 00:00:00 · no active restock countdown";
        }
        else if (_syncedTraderDeadlines.TryGetValue(selected.Id, out var reset) && reset > now)
        {
            string source = state is { Confirmed: false } ? "Earlier sync" : "Synced";
            TraderSyncedTime.Text = $"{source} · {TraderWatch.Format(reset - now)} remaining";
        }
        else if (state is { Confirmed: false })
        {
            TraderSyncedTime.Text = "Unconfirmed in the latest sync · " + state.Reason;
        }
        else
        {
            TraderSyncedTime.Text = state is { Confirmed: true }
                ? "The synced countdown has finished."
                : "No synced countdown. Open Trading in Tarkov to sync.";
        }
    }

    private void ApplyTraderScreenSync(IReadOnlyList<TraderCountdown> timers)
    {
        var now = DateTimeOffset.UtcNow;
        var merged = _syncedTraderDeadlines.ToDictionary(p => p.Key, p => p.Value);
        foreach (var zero in _screenClockStates.Where(s => s.Confirmed && s.Countdown == TimeSpan.Zero))
            merged.Remove(zero.TraderId);

        foreach (var timer in timers)
        {
            merged[timer.TraderId] = timer.ResetsAt;
            var watched = _traderRows.FirstOrDefault(row => row.Id == timer.TraderId);
            if (watched is null || timer.ResetsAt <= now) continue;
            if (Math.Abs((watched.Timer.ResetsAt - timer.ResetsAt).TotalSeconds) <= 1
                && watched.Timer.Source == "screen") continue;

            // The old deadline may have arrived while the batch was reading its replacement.
            if (TraderWatch.IsDue(watched.Timer, now)) _traderPending.Enqueue(watched.Timer with { Notified = true });
            watched.Timer = timer;
        }
        _syncedTraderDeadlines = merged;
        SaveTraderWatches();
        RefreshTraderRows(now);
        ConfigureTraderTimer();
    }
}
