using System.Windows;
using System.Windows.Controls;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private const int KappaHomeMode = 3;
    private CollectorChecklist? _collectorChecklist;
    private KappaTasks? _kappaTaskList;
    private IReadOnlySet<string> _collectorIds = new HashSet<string>();
    private CollectorProgress? _collectorProgress;
    private CancellationTokenSource? _kappaScan;

    private sealed record CollectorRow(string ItemId, string DisplayName, string? FindTip, bool IsFound, bool NeedsCheck)
    {
        public Uri IconUri => new($"pack://application:,,,/Assets/CollectorIcons/{ItemId}.png");
        public string FoundLabel => $"Mark {DisplayName} found";
    }

    private sealed record KappaTaskRow(string Id, string Name, string? Trader, bool IsComplete)
    {
        public Visibility TraderVisibility => Trader is null ? Visibility.Collapsed : Visibility.Visible;
    }

    private string CollectorProgressPath => Path.Combine(DataFolder, _settings.KappaPve ? "collector-pve.json" : "collector-pvp.json");

    private void InitializeCollector()
    {
        KappaHoverSoundBox.IsChecked = _settings.KappaHoverSound;
        KappaOverlayShortcutBox.IsChecked = _settings.KappaOverlayShortcut;
        try
        {
            _kappaTaskList = KappaTasks.Load(Path.Combine(AppContext.BaseDirectory, "Assets", "kappa-tasks.json"));
            KappaTaskDate.Text = $"Tasks checked {_kappaTaskList.CheckedOn:d MMM yyyy} · tarkov.dev";
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            KappaTaskStatus.Text = "The Kappa task list could not be loaded. Check that the complete ZIP was extracted.";
            FailureDiagnostics.TryWrite(App.ErrorLogPath, "Kappa task list", error);
        }
        try
        {
            _collectorChecklist = CollectorChecklist.Load(Path.Combine(AppContext.BaseDirectory, "Assets", "collector-items.json"));
            _collectorIds = _collectorChecklist.Items.Select(item => item.ItemId).ToHashSet(StringComparer.Ordinal);
            KappaListDate.Text = $"Collector list checked {_collectorChecklist.CheckedOn:d MMM yyyy} · tarkov.dev";
            KappaGameMode.SelectedIndex = _settings.KappaPve ? 1 : 0;
            LoadCollectorProgress();
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            KappaScanStatus.Text = "The Collector item list could not be loaded. Check that the complete ZIP was extracted.";
            SetCollectorScanning(false);
            FailureDiagnostics.TryWrite(App.ErrorLogPath, "Collector item list", error);
        }
    }

    private void ShowKappaHome_Click(object sender, RoutedEventArgs e) => ShowHomeMode(KappaHomeMode, true);

    private void ShowKappaItems_Click(object sender, RoutedEventArgs e) => SelectKappaTasks(false);
    private void ShowKappaTasks_Click(object sender, RoutedEventArgs e) => SelectKappaTasks(true);

    private void SelectKappaTasks(bool showTasks)
    {
        KappaItemsSection.Visibility = showTasks ? Visibility.Collapsed : Visibility.Visible;
        KappaTasksSection.Visibility = showTasks ? Visibility.Visible : Visibility.Collapsed;
        KappaItemsTab.FontWeight = showTasks ? FontWeights.Normal : FontWeights.Bold;
        KappaTasksTab.FontWeight = showTasks ? FontWeights.Bold : FontWeights.Normal;
        KappaHomePage.ScrollToTop();
    }

    private void KappaGameMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (!_formReady || _kappaScan is not null || KappaGameMode.SelectedIndex < 0) return;
        _settings.KappaPve = KappaGameMode.SelectedIndex == 1;
        LoadCollectorProgress();
        try { _settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            KappaScanStatus.Text = "Could not remember your game mode setting.";
        }
    }

    private void LoadCollectorProgress()
    {
        if (_collectorChecklist is null) return;
        try
        {
            _collectorProgress = CollectorProgress.Load(CollectorProgressPath, _collectorIds);
            KappaScanStatus.Text = "";
            if (_kappaTaskList is not null) KappaTaskStatus.Text = "";
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            _collectorProgress = null;
            KappaScanStatus.Text = "Saved Collector progress could not be read for this game mode.";
            if (_kappaTaskList is not null) KappaTaskStatus.Text = KappaScanStatus.Text;
            FailureDiagnostics.TryWrite(App.ErrorLogPath, "Collector progress", error);
        }
        SetCollectorScanning(false);
        RefreshCollectorRows();
        RefreshKappaTasks();
    }

    private void RefreshCollectorRows()
    {
        if (_collectorChecklist is not { } list) return;
        var progress = _collectorProgress ?? CollectorProgress.Empty;
        var rows = list.Items.Select(item => new CollectorRow(item.ItemId,
            item.Count > 1 ? $"{item.Name} ×{item.Count}" : item.Name, item.FindTip,
            progress.IsFound(item.ItemId), progress.NeedsCheck(item.ItemId))).ToArray();
        int found = rows.Count(row => row.IsFound);
        int toCheck = rows.Count(row => row.NeedsCheck);
        KappaSummary.Text = $"{found}/{rows.Length} found · {rows.Length - found - toCheck} needed"
            + (toCheck > 0 ? $" · {toCheck} to check" : "");
        KappaClearScansButton.IsEnabled = _kappaScan is null && progress.HasScanMarks();
        KappaItems.ItemsSource = rows.Where(row => KappaOutstandingOnly.IsChecked != true || !row.IsFound)
            .OrderBy(row => row.IsFound).ThenBy(row => row.DisplayName).ToArray();
        RefreshKappaOverlay();
    }

    private void FilterKappaItems_Click(object sender, RoutedEventArgs e) => RefreshCollectorRows();

    private void MarkCollectorFound_Click(object sender, RoutedEventArgs e)
    {
        if (_kappaScan is not null || _collectorProgress is null
            || sender is not CheckBox { DataContext: CollectorRow row } box || !_collectorIds.Contains(row.ItemId)) return;
        if (!UpdateCollectorProgress(current => current.SetFound(row.ItemId, box.IsChecked == true)))
            RefreshCollectorRows();
    }

    private void RefreshKappaTasks()
    {
        if (_kappaTaskList is not { } list) return;
        var completed = (_collectorProgress?.CompletedSteps ?? []).ToHashSet(StringComparer.Ordinal);
        int quests = list.Tasks.Count(task => completed.Contains(task.Id));
        int requirements = list.Requirements.Count(task => completed.Contains(task.Id));
        KappaTaskSummary.Text = $"{quests}/{list.Tasks.Length} quests · {requirements}/{list.Requirements.Length} requirements";
        KappaTaskRows.ItemsSource = Rows(list.Tasks);
        KappaRequirementRows.ItemsSource = Rows(list.Requirements);

        KappaTaskRow[] Rows(IEnumerable<KappaTask> tasks) => tasks
            .Select(task => new KappaTaskRow(task.Id, task.Name, task.Trader, completed.Contains(task.Id)))
            .Where(row => KappaOpenTasksOnly.IsChecked != true || !row.IsComplete).ToArray();
    }

    private void FilterKappaTasks_Click(object sender, RoutedEventArgs e) => RefreshKappaTasks();

    private void MarkKappaTask_Click(object sender, RoutedEventArgs e)
    {
        if (_kappaScan is not null || _collectorProgress is null || sender is not CheckBox { DataContext: KappaTaskRow row } box) return;
        if (!UpdateCollectorProgress(current => current.MarkStep(row.Id, box.IsChecked == true)))
            RefreshKappaTasks();
    }

    private void KappaHoverSound_Click(object sender, RoutedEventArgs e)
    {
        bool previous = _settings.KappaHoverSound;
        _settings.KappaHoverSound = KappaHoverSoundBox.IsChecked == true;
        try { _settings.Save(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _settings.KappaHoverSound = previous;
            KappaHoverSoundBox.IsChecked = previous;
            KappaScanStatus.Text = "Could not save the Kappa sound setting.";
        }
    }

    private void ClearCollectorSightings_Click(object sender, RoutedEventArgs e)
    {
        if (_kappaScan is null && _collectorProgress?.HasScanMarks() == true
            && UpdateCollectorProgress(current => current.ClearScans()))
            KappaScanStatus.Text = "Scan marks cleared for this mode.";
    }

    private bool UpdateCollectorProgress(Func<CollectorProgress, CollectorProgress> change)
    {
        string path = CollectorProgressPath;
        try
        {
            Directory.CreateDirectory(DataFolder);
            // A second open copy of the app must read the latest marks before
            // committing any edit. The lock is released if this process exits.
            using var held = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            var current = CollectorProgress.Load(path, _collectorIds);
            var next = change(current);
            next.Save(path);
            _collectorProgress = next;
            RefreshCollectorRows();
            RefreshKappaTasks();
            if (_kappaTaskList is not null) KappaTaskStatus.Text = "";
            return true;
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            KappaScanStatus.Text = "Could not save Kappa progress. Try again.";
            if (_kappaTaskList is not null) KappaTaskStatus.Text = KappaScanStatus.Text;
            FailureDiagnostics.TryWrite(App.ErrorLogPath, "Save Collector progress", error);
            return false;
        }
    }

    private void SetCollectorScanning(bool busy)
    {
        KappaScanButton.Content = busy ? "Cancel scan" : "Scan visible stash and boxes";
        KappaScanButton.IsEnabled = _collectorProgress is not null;
        KappaOverlayButton.IsEnabled = KappaMoveOverlayButton.IsEnabled = KappaScanButton.IsEnabled;
        KappaGameMode.IsEnabled = !busy;
        KappaItems.IsEnabled = !busy && _collectorProgress is not null;
        KappaTasksTab.IsEnabled = !busy;
        KappaTaskRows.IsEnabled = !busy && _collectorProgress is not null;
        KappaRequirementRows.IsEnabled = KappaTaskRows.IsEnabled;
        KappaClearScansButton.IsEnabled = !busy && _collectorProgress?.HasScanMarks() == true;
        KappaScanProgress.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        KappaScanProgress.IsIndeterminate = true;
    }

    private async void ScanKappa_Click(object sender, RoutedEventArgs e)
    {
        if (_kappaScan is { } active)
        {
            active.Cancel();
            return;
        }
        if (_collectorProgress is null || _closing || _updating || _updatePromptOpen) return;
        if (_running is not null || _scanCountdown is not null || _syncingTraders)
        {
            KappaScanStatus.Text = "Wait for the current scan to finish.";
            return;
        }

        using var scan = CancellationTokenSource.CreateLinkedTokenSource(_dataLifetime.Token);
        _kappaScan = scan;
        var token = scan.Token;
        SetCollectorScanning(true);
        bool gateHeld = false;
        try
        {
            _pendingItemClick?.Cancel();
            _itemRunning?.Cancel();
            var reader = await ReaderAsync().WaitAsync(token);
            if (!reader.IconsReady)
            {
                KappaScanStatus.Text = "Preparing shared item images. The first download is about 97 MB.";
                await PreparePriceImagesAsync().WaitAsync(token);
                if (!reader.IconsReady)
                {
                    KappaScanStatus.Text = "Item images unavailable. Prepare or import images from the Item Values page.";
                    return;
                }
            }

            await _itemGate.WaitAsync(token);
            gateHeld = true;
            for (int seconds = 3; seconds > 0; seconds--)
            {
                KappaScanStatus.Text = $"Switch to Tarkov · scanning in {seconds}…";
                await Task.Delay(TimeSpan.FromSeconds(1), token);
            }
            token.ThrowIfCancellationRequested();
            nint foreground = Native.GetForegroundWindow();
            if (!ItemClickListener.IsTarkovWindow(foreground))
            {
                KappaScanStatus.Text = "Open your stash in Tarkov and switch to the game during the countdown.";
                return;
            }

            using var capture = ItemCapture.WindowMonitor(foreground);
            bool rotated = _settings.ScanRotatedItemIcons;
            KappaScanStatus.Text = "Finding visible inventory slots…";
            var progress = new Progress<ScanProgress>(value =>
            {
                if (_closing || _kappaScan != scan || token.IsCancellationRequested) return;
                KappaScanProgress.IsIndeterminate = false;
                KappaScanProgress.Value = value.Total > 0 ? 100d * value.Completed / value.Total : 0;
                KappaScanStatus.Text = $"Checking slot {value.Completed} of {value.Total}…";
            });
            var result = await Task.Run(() => reader.ScanCollector(capture.Image, capture.Bounds.Size, _collectorIds, rotated, token, progress), token);
            token.ThrowIfCancellationRequested();
            ApplyCollectorScan(result);
        }
        catch (OperationCanceledException)
        {
            if (!_closing) KappaScanStatus.Text = "Kappa scan cancelled.";
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            FailureDiagnostics.TryWrite(App.ErrorLogPath, "Collector scan", error);
            if (!_closing) KappaScanStatus.Text = "Could not scan the stash. Keep Tarkov visible and try again.";
        }
        finally
        {
            if (gateHeld) _itemGate.Release();
            _kappaScan = null;
            if (!_closing) SetCollectorScanning(false);
        }
    }

    private void ApplyCollectorScan(CollectorScan result)
    {
        if (_collectorChecklist is not { } checklist) return;
        if (result.Cells == 0)
        {
            KappaScanStatus.Text = "No inventory slots detected. Keep the stash or an open box visible and scan again.";
            return;
        }
        if (result.ItemIds.Count == 0 && result.PossibleItemIds.Count == 0)
        {
            KappaScanStatus.Text = "No Collector items identified in this view. Scroll or open another box to continue.";
            return;
        }

        // A unique sighting establishes one copy in this view.
        var multiCopy = checklist.Items.Where(item => item.Count > 1).Select(item => item.ItemId).ToHashSet();
        var found = result.ItemIds.Except(multiCopy).ToArray();
        var toCheck = result.PossibleItemIds.Union(result.ItemIds.Intersect(multiCopy)).ToArray();
        if (UpdateCollectorProgress(current => current.RecordScan(found, toCheck, _collectorIds)))
            KappaScanStatus.Text = $"This scan · {found.Length} found · {toCheck.Length} possible";
    }

    private void KappaHelp_Click(object sender, RoutedEventArgs e)
    {
        OpenToolHelp("KAPPA HELP", "Kappa", KappaHomeMode, KappaHelpButton);
        AddHelpSection("SCAN YOUR STASH",
            "Open your stash or one or more junk boxes. Select Scan visible stash and boxes, then switch to Tarkov during the countdown. Scroll to another section or open another container and scan again to add to the same checklist.");
        AddHelpSection("READ THE ITEM LIST",
            "Green means Found. Scans tick confirmed items automatically. Red means still needed and orange means check a possible match. Tick or untick any item to correct the list. Find tips suggest maps, containers or Scav gear to check. Check Found in Raid in Tarkov before handing items to Fence.");
        AddHelpSection("QUICK CHECK IN RAID",
            "Show overlay displays the remaining item names. Enable the Ctrl+F9 shortcut to show or hide it from Tarkov. Select Move overlay in this tab, then drag it into place. StashScanner saves the position and locks the overlay after the drag.");
        AddHelpSection("TASKS AND HOVER ALERTS",
            "Open Tasks to tick off quests, player level, scav karma and trader loyalty. Enable automatic hover lookup in Item Values to see a gold Kappa alert for items you still need. You can mute the ping from the Items tab.");
        AddHelpSection("KEEP PROGRESS BY MODE",
            "PvP and PvE save their own scan marks and manual ticks on this PC. Clear scans removes automatic ticks and possible matches for the selected mode. Use manual ticks for items you have equipped, stored off-screen or handed in.");
    }
}
