using System.Drawing.Imaging;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using StashLens.Models;
using StashLens.Recognition;
using StashLens.Services;
using Color = System.Windows.Media.Color;
using Drawing = System.Drawing;
using SolidColorBrush = System.Windows.Media.SolidColorBrush;
using TranslateTransform = System.Windows.Media.TranslateTransform;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckCollectorAsync(string directory, Action<bool, string> require)
    {
        const string egg = "62a09cfe4f842e1bd12da3e4";
        const string armour = "62a09d79de7ac81993580530";
        const string tape = "590c2c9c86f774245b1f03f2";
        const string phone = "5bc9b720d4351e450201234b";
        const string mask = "5e54f79686f7744022011103";
        const string eggName = "Golden egg";
        const string phoneName = "Golden 1GPhone smartphone";
        const string maskName = "Pestily plague mask";
        var reader = await ReaderAsync();
        if (!reader.IconsReady)
            await Task.Run(() => reader.InitializeIcons(ItemImageData.Icons, false, CancellationToken.None));

        // Generated inventory layout, with the original canonical PNGs.
        using var frame = new Drawing.Bitmap(1920, 1080, PixelFormat.Format24bppRgb);
        using (var drawing = Drawing.Graphics.FromImage(frame))
        using (var separator = new Drawing.Pen(Drawing.Color.FromArgb(73, 81, 84)))
        using (var itemBackground = new Drawing.SolidBrush(Drawing.Color.FromArgb(34, 28, 38)))
        {
            drawing.Clear(Drawing.Color.FromArgb(23, 24, 25));
            DrawGrid(110, 100, 5, 5);
            DrawGrid(780, 144, 7, 7);
            DrawItem(173, 163, egg);
            DrawItem(236, 226, tape);
            DrawItem(843, 207, armour);
            DrawItem(1032, 207, egg);

            void DrawGrid(int left, int top, int columns, int rows)
            {
                for (int x = 0; x <= columns; x++)
                    drawing.DrawLine(separator, left + x * 63, top, left + x * 63, top + rows * 63);
                for (int y = 0; y <= rows; y++)
                    drawing.DrawLine(separator, left, top + y * 63, left + columns * 63, top + y * 63);
            }

            void DrawItem(int left, int top, string id)
            {
                using var image = new Drawing.Bitmap(Path.Combine(ItemImageData.Icons, id + ".png"));
                drawing.FillRectangle(itemBackground, left + 1, top + 1, image.Width - 2, image.Height - 2);
                drawing.DrawImageUnscaled(image, left, top);
                drawing.DrawRectangle(separator, left, top, image.Width - 1, image.Height - 1);
            }
        }
        frame.Save(Path.Combine(directory, "generated-collector-stash.png"), ImageFormat.Png);
        var result = await Task.Run(() => reader.ScanCollector(frame, frame.Size, _collectorIds, true, CancellationToken.None));
        require(result.ItemIds.SetEquals([egg, armour]),
            $"Generated junk box and stash identify the golden egg and multi-slot DRD armour only (cells {result.Cells}, IDs {string.Join(", ", result.ItemIds)})");

        CollectorScan ambiguous;
        using (var alternateReader = new ItemVisionReader(_items.Items.Where(item => item.Id == egg || item.Id == phone).ToArray()))
        {
            string templates = Directory.CreateTempSubdirectory("stashscanner-collector-tie-").FullName;
            try
            {
                // This test deliberately assigns identical pixels to two IDs to exercise abstention.
                string original = Path.Combine(ItemImageData.Icons, egg + ".png");
                File.Copy(original, Path.Combine(templates, egg + ".png"));
                File.Copy(original, Path.Combine(templates, phone + ".png"));
                ambiguous = await Task.Run(() =>
                {
                    alternateReader.InitializeIcons(templates, false, CancellationToken.None);
                    return alternateReader.ScanCollector(frame, frame.Size, _collectorIds, true, CancellationToken.None);
                });
            }
            finally { Directory.Delete(templates, recursive: true); }
        }
        require(ambiguous.ItemIds.Count == 0 && ambiguous.PossibleItemIds.SetEquals([egg, phone]),
            "Indistinguishable Collector templates produce possible matches without auto-ticking either item");

        string pvpPath = Path.Combine(DataFolder, "collector-pvp.json");
        string pvePath = Path.Combine(DataFolder, "collector-pve.json");
        string[] paths = [pvpPath, pvePath, pvpPath + ".lock", pvePath + ".lock"];
        var backups = paths.Select(path => File.Exists(path) ? File.ReadAllBytes(path) : null).ToArray();
        var previousMode = _settings.KappaPve;
        try
        {
            CollectorProgress.Empty.Save(pvpPath);
            CollectorProgress.Empty.Save(pvePath);
            KappaModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            KappaGameMode.SelectedIndex = 0;
            LoadCollectorProgress();
            require(KappaHomePage.IsVisible && KappaScanButton.IsEnabled && KappaItems.Items.Count == 44,
                "The Kappa tab opens a scannable Collector list from the package");
            UpdateLayout();
            var icons = Descendants(KappaItems).OfType<Image>().ToArray();
            require(icons.Length == 44 && icons.All(image => DockPanel.GetDock(image) == Dock.Left
                && image.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 }),
                "Every packaged Collector row displays its embedded icon on the left");
            var tips = Descendants(KappaItems).OfType<TextBlock>()
                .Count(text => text.DataContext is CollectorRow row && text.Text == row.FindTip && text.TextWrapping == TextWrapping.Wrap);
            require(tips == 44, "Every Collector row displays its mapped find tip with wrapping");
            ApplyCollectorScan(result);
            require(Checkbox(KappaItems, $"Mark {eggName} found").IsChecked == true
                && NameColour(eggName) == Color.FromRgb(156, 214, 154)
                && NameColour(maskName) == Color.FromRgb(243, 142, 133)
                && CollectedLast(), "A confirmed scan ticks green Found items and lists red needed items first");
            ApplyCollectorScan(ambiguous);
            require(Checkbox(KappaItems, $"Mark {phoneName} found").IsChecked == false
                && NameColour(phoneName) == Color.FromRgb(245, 179, 106)
                && KappaSummary.Text == "2/44 found · 41 needed · 1 to check" && CollectedLast(),
                "A possible match stays orange and unticked above found items");
            await CheckKappaQuickOverlayAsync(eggName, phoneName, directory, require);
            ApplyCollectorScan(result);
            require(_collectorProgress is { Seen.Length: 2, Possible.Length: 1 },
                "Rescanning the same stash preserves unique confirmed and possible IDs");
            CheckKappaHoverFeedback(mask, tape, require);
            KappaGameMode.SelectedIndex = 1;
            require(KappaSummary.Text == "0/44 found · 44 needed", "The PvE checklist is independent of the PvP scan");
            KappaGameMode.SelectedIndex = 0;
            require(_collectorProgress is { Seen.Length: 2, Possible.Length: 1 },
                "Returning to PvP restores confirmed and possible matches");
            Tick(KappaItems, $"Mark {eggName} found", false);
            require(_collectorProgress?.IsFound(egg) == false && NameColour(eggName) == Color.FromRgb(243, 142, 133)
                && CollectedLast(), "Unticking an automatically found item turns it red and reorders the list");
            Tick(KappaItems, $"Mark {eggName} found", true);
            require(_collectorProgress?.IsFound(egg) == true && NameColour(eggName) == Color.FromRgb(156, 214, 154)
                && CollectedLast(), "Manually ticking an item turns it green and moves it below needed items");
            require(Descendants(KappaItems).OfType<CheckBox>().Count() == 44, "Each Collector item has one Found checkbox");

            KappaTasksTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            require(KappaTasksSection.IsVisible && KappaTaskRows.Items.Count == 11 && KappaRequirementRows.Items.Count == 9,
                "The Kappa Tasks tab shows quests and individual requirements from the package");
            Tick(KappaRequirementRows, "Reach +3.00 Fence reputation (scav karma)", true);
            Tick(KappaTaskRows, "Sew it Good - Part 2", true);
            require(KappaTaskSummary.Text == "1/11 quests · 1/9 requirements", "Quest and reputation checkboxes update progress totals");
            KappaGameMode.SelectedIndex = 1;
            require(KappaTaskSummary.Text == "0/11 quests · 0/9 requirements", "PvE has independent requirements and quest progress");
            KappaGameMode.SelectedIndex = 0;
            require(Checkbox(KappaRequirementRows, "Reach +3.00 Fence reputation (scav karma)").IsChecked == true
                && Checkbox(KappaTaskRows, "Sew it Good - Part 2").IsChecked == true,
                "The marked PvP boxes are restored on returning to that mode");
            KappaOpenTasksOnly.IsChecked = true;
            KappaOpenTasksOnly.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            require(KappaTaskRows.Items.Count == 10 && KappaRequirementRows.Items.Count == 8,
                "Hide completed filters the marked quest and reputation rows");
            KappaOpenTasksOnly.IsChecked = false;
            KappaOpenTasksOnly.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            KappaItemsTab.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            KappaClearScansButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            require(_collectorProgress is { Seen.Length: 0, Possible.Length: 0, CompletedSteps.Length: 2 }
                && _collectorProgress.IsFound(egg) && !_collectorProgress.IsFound(armour),
                "Clear scans removes the automatic marks and keeps manual items, requirements and quests");

            bool CollectedLast()
            {
                var rows = KappaItems.Items.Cast<CollectorRow>().ToArray();
                return rows.SequenceEqual(rows.OrderBy(row => row.IsFound));
            }

            Color NameColour(string name)
            {
                UpdateLayout();
                var text = Descendants(KappaItems).OfType<TextBlock>().Single(text => text.Text == name);
                return ((SolidColorBrush)text.Foreground).Color;
            }

            CheckBox Checkbox(ItemsControl rows, string name)
            {
                UpdateLayout();
                return Descendants(rows).OfType<CheckBox>().Single(box => AutomationProperties.GetName(box) == name);
            }

            void Tick(ItemsControl rows, string name, bool value)
            {
                var box = Checkbox(rows, name);
                box.SetCurrentValue(ToggleButton.IsCheckedProperty, (bool?)value);
                box.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            }
        }
        finally
        {
            for (int i = 0; i < paths.Length; i++)
            {
                if (backups[i] is { } bytes) File.WriteAllBytes(paths[i], bytes);
                else File.Delete(paths[i]);
            }
            KappaGameMode.SelectedIndex = previousMode ? 1 : 0;
            LoadCollectorProgress();
            SelectKappaTasks(false);
            ShowHomeMode(1);
        }
    }

    private async Task CheckKappaQuickOverlayAsync(string found, string possible, string directory, Action<bool, string> require)
    {
        var area = System.Windows.Forms.Screen.FromHandle(_handle).WorkingArea;
        int? previousX = _settings.KappaOverlayX, previousY = _settings.KappaOverlayY;
        double previousTextSize = _settings.ItemOverlayTextSize;
        double previousBackdrop = _settings.ItemOverlayBackdrop;
        double previousOpacity = PinnedOpacitySlider.Value;
        try
        {
            _settings.ItemOverlayTextSize = 14;
            SaveKappaOverlayPosition(area.Left + 16, area.Top + 16);
            KappaOverlayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var overlay = _kappaOverlay ?? throw new InvalidOperationException("The quick Kappa checklist did not open.");
            var handle = new WindowInteropHelper(overlay).Handle;
            const long clickThrough = Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE;
            require(overlay.IsVisible && !overlay.IsHitTestVisible && !overlay.ShowActivated
                && (Native.GetExtendedStyle(handle).ToInt64() & clickThrough) == clickThrough,
                "The quick Kappa checklist is visible, click-through and nonactivating");
            var names = Descendants(overlay).OfType<TextBlock>().SelectMany(text => text.Inlines.OfType<Run>()).ToArray();
            require(names.All(name => name.Text != found)
                && names.Any(name => name.Text == possible && name.Foreground == PriceStatusEdges.ValueBrush(ItemValueBand.Medium)),
                "The quick checklist omits found items and identifies possible matches in orange");
            require(Native.TryGetWindowBounds(handle, out var bounds) && area.Contains(bounds)
                && bounds.Left == Math.Min(area.Left + 16, area.Right - bounds.Width)
                && bounds.Top == Math.Min(area.Top + 16, area.Bottom - bounds.Height)
                && AppSettings.Load().KappaOverlayX == area.Left + 16 && AppSettings.Load().KappaOverlayY == area.Top + 16,
                "The quick checklist restores its saved position within the monitor work area");

            var track = Descendants(overlay).OfType<StackPanel>().Single(panel => panel.RenderTransform is TranslateTransform);
            var offset = (TranslateTransform)track.RenderTransform;
            double fullWidth = overlay.ActualWidth;
            require(overlay.ActualHeight <= 26.5 && fullWidth <= 640.5 && track.Parent is Canvas { ClipToBounds: true },
                "The quick checklist fits in a single clipped line");
            double start = offset.X;
            await Task.Delay(300);
            require(offset.X < start, "The remaining names scroll across the visible Kappa strip");

            overlay.SetItems(false, [("Cord", false)]);
            var repeats = track.Children.OfType<TextBlock>().ToArray();
            require(overlay.ActualWidth < fullWidth / 2 && repeats.Length == 2
                && repeats.All(line => line.Inlines.OfType<Run>().Any(run => run.Text.Trim() == "│ Start │")),
                "A short Kappa list has two compact copies with a start separator in each cycle");
            double secondLeft = repeats[1].TransformToAncestor(track).Transform(new Point()).X;
            require(Math.Abs(secondLeft - repeats[0].ActualWidth) < .5,
                "The next Kappa cycle begins directly after the first without an empty span");
            var wrapTimer = System.Diagnostics.Stopwatch.StartNew();
            double previousOffset = offset.X;
            bool wrapped = false;
            while (!wrapped && wrapTimer.Elapsed < TimeSpan.FromSeconds(6))
            {
                await Task.Delay(80);
                double currentOffset = offset.X;
                wrapped = currentOffset > previousOffset + 2;
                previousOffset = currentOffset;
            }
            require(wrapped && offset.HasAnimatedProperties, "The short Kappa list wraps and keeps scrolling");

            PinnedOpacitySlider.Value = .65;
            _settings.ItemOverlayTextSize = 20;
            _settings.ItemOverlayBackdrop = .45;
            RefreshItemDisplaySettings();
            var priceView = new PriceTextView(null, "", .45, 20);
            require(Math.Abs(overlay.Opacity - .65) < .001
                && overlay.Content is Border { Background: SolidColorBrush kappaBackdrop }
                && priceView.Background is SolidColorBrush priceBackdrop && kappaBackdrop.Color == priceBackdrop.Color
                && repeats.All(line => line.FontSize == 20 && line.FontFamily.Source == TextElement.GetFontFamily(priceView).Source)
                && overlay.ActualHeight >= repeats[0].ActualHeight + 5,
                "The open Kappa strip uses the pinned panel opacity, backdrop, font and text size");
            RefreshKappaOverlay();

            KappaMoveOverlayButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            require(overlay.IsHitTestVisible && (Native.GetExtendedStyle(handle).ToInt64() & clickThrough) == 0,
                "Move overlay enables dragging on the visible checklist");
            PressShortcut();
            require(!overlay.IsVisible && !overlay.IsHitTestVisible, "The shortcut hides the checklist and exits move mode");
            PressShortcut();
            require(overlay.IsVisible && !overlay.IsHitTestVisible, "The shortcut reopens the checklist in click-through mode");
            var sample = KappaItems.Items.OfType<CollectorRow>().Where(row => !row.IsFound).Take(7)
                .Select(row => (row.DisplayName, row.NeedsCheck)).ToArray();
            overlay.SetItems(false, sample);
            RenderWindow(overlay, directory, "kappa-overlay-strip.png", overlay.ActualWidth, overlay.ActualHeight);

            void PressShortcut()
            {
                bool handled = false;
                WindowProc(_handle, Native.WM_HOTKEY, new nint(KappaOverlayHotkeyId), 0, ref handled);
                require(handled, "The main window handles the Kappa overlay shortcut");
            }
        }
        finally
        {
            _kappaOverlay?.Close();
            _settings.KappaOverlayX = previousX;
            _settings.KappaOverlayY = previousY;
            _settings.ItemOverlayTextSize = previousTextSize;
            _settings.ItemOverlayBackdrop = previousBackdrop;
            PinnedOpacitySlider.Value = previousOpacity;
            RefreshItemDisplaySettings();
            _settings.Save();
        }
    }

    private void CheckKappaHoverFeedback(string egg, string unrelated, Action<bool, string> require)
    {
        var wanted = _items.Items.Single(item => item.Id == egg) with { Market24h = null, TraderRubles = null };
        var regular = _items.Items.Single(item => item.Id == unrelated);
        var overlayMode = _settings.ItemOverlayMode;
        bool sound = _settings.KappaHoverSound;
        var content = ValueQuoteContent.Content;
        string status = ValueStateText.Text;
        _itemCard?.Close();
        _itemPanel?.Close();
        try
        {
            _settings.KappaHoverSound = false;
            _settings.ItemOverlayMode = 0;
            Show(wanted);
            require(HasAlert(_itemCard) && _itemPanel is null && !ShouldPingKappaItem(egg, TimeSpan.Zero),
                "A needed Collector item shows the gold cursor badge without a quote or sound when muted");
            _itemCard?.Close();
            _settings.ItemOverlayMode = 1;
            Show(wanted);
            require(HasAlert(_itemPanel) && _itemCard is null, "Pinned-only placement displays the same gold Kappa badge");
            _settings.ItemOverlayMode = 2;
            Show(wanted);
            require(HasAlert(_itemPanel) && HasAlert(_itemCard), "Combined placement shows the badge in both price overlays");
            Show(regular);
            require(!HasAlert(_itemCard) && !HasAlert(_itemPanel), "Hovering a non-Collector item clears the Kappa badge");
            Show(wanted, hover: false);
            require(!HasAlert(_itemCard) && !HasAlert(_itemPanel), "An explicit item lookup does not trigger the hover alert");
            ApplyCollectorScan(new(1, new HashSet<string> { egg }, new HashSet<string>()));
            require(_collectorProgress?.IsFound(egg) == true, "A confirmed scan marks the hovered item as found");
            Show(wanted);
            require(!HasAlert(_itemCard) && !HasAlert(_itemPanel), "A found item stops triggering the Kappa badge");
            require(UpdateCollectorProgress(current => current.SetFound(egg, false)), "Undo the scan mark for the next hover");
            Show(wanted);
            ClearBusyItemFeedback("Item lookup cancelled.");
            require(!HasAlert(_itemCard) && !HasAlert(_itemPanel), "Clearing a cancelled lookup removes the Kappa badge");

            _settings.KappaHoverSound = true;
            require(ShouldPingKappaItem(egg, TimeSpan.Zero)
                && !ShouldPingKappaItem(egg, TimeSpan.FromSeconds(1))
                && ShouldPingKappaItem(egg, TimeSpan.FromSeconds(8)),
                "The sound can play again after the same-item cooldown without affecting the visual alert");
            require(!CreateNotificationTone(.55, 1120).SequenceEqual(CreateNotificationTone(.55)),
                "The Kappa ping uses different PCM samples from the trader notification");
        }
        finally
        {
            _itemCard?.Close();
            _itemPanel?.Close();
            _settings.ItemOverlayMode = overlayMode;
            _settings.KappaHoverSound = sound;
            _lastKappaPing.Clear();
            ValueQuoteContent.Content = content;
            UpdateItemFeedbackText(status);
        }

        void Show(ItemQuote quote, bool hover = true)
        {
            ShowItemFeedback(new(0, 0, 1000, 750), new(300, 500), quote, "", PriceScanState.Succeeded, fromHover: hover);
            _itemPanel?.UpdateLayout();
            _itemCard?.UpdateLayout();
        }

        static bool HasAlert(Window? window) => window is not null && Descendants(window).OfType<TextBlock>()
            .Any(text => text.Visibility == Visibility.Visible && text.Text == AppTheme.KappaNeededNotice
                && text.Foreground == AppTheme.KappaAccent);
    }
}
