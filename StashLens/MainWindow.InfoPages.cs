using System.Diagnostics;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using StashLens.Recognition;

namespace StashLens;

public partial class MainWindow
{
    private Action? _returnFromInfo;

    private void SelectPage(ScrollViewer selected)
    {
        if (selected != KappaHomePage) _kappaScan?.Cancel();
        // Hidden pages share the same viewport and keep their scroll extents measurable.
        foreach (var page in _windowPages)
            page.Visibility = page == selected ? Visibility.Visible : Visibility.Hidden;

        ItemModeButton.FontWeight = selected == ValueHomePage ? FontWeights.Bold : FontWeights.Normal;
        AmmoModeButton.FontWeight = selected == HomePage ? FontWeights.Bold : FontWeights.Normal;
        TraderModeButton.FontWeight = selected == TraderHomePage ? FontWeights.Bold : FontWeights.Normal;
        KappaModeButton.FontWeight = selected == KappaHomePage ? FontWeights.Bold : FontWeights.Normal;
        if (selected != InfoPage) _returnFromInfo = null;
    }

    private void OpenInfoPage(string title, string? backLabel = null, Action? goBack = null, string? backName = null)
    {
        _returnFromInfo = goBack;
        InfoTitle.Text = title;
        InfoBody.Children.Clear();
        InfoActionStatus.Visibility = Visibility.Collapsed;
        foreach (var button in new[] { InfoBackTop, InfoBackBottom })
        {
            button.Content = backLabel is null ? "" : $"‹  {backLabel}";
            button.Visibility = goBack is null ? Visibility.Collapsed : Visibility.Visible;
            AutomationProperties.SetName(button, backName ?? backLabel ?? "");
        }
        SelectPage(InfoPage);
        InfoPage.ScrollToTop();
        if (goBack is not null) FocusAfterNavigation(InfoBackTop);
    }

    private void InfoBack_Click(object sender, RoutedEventArgs e) => _returnFromInfo?.Invoke();

    private void FocusAfterNavigation(Button button)
    {
        Dispatcher.InvokeAsync(() =>
        {
            if (!_closing && button.IsVisible) button.Focus();
        }, DispatcherPriority.Input);
    }

    private void OpenToolHelp(string title, string tool, int mode, Button helpButton)
    {
        OpenInfoPage(title, "Back to tool", () =>
        {
            ShowHomeMode(mode);
            FocusAfterNavigation(helpButton);
        }, $"Back to {tool}");
    }

    private void ItemHelp_Click(object sender, RoutedEventArgs e)
    {
        OpenToolHelp("ITEM VALUES HELP", "Item Values", 0, ItemHelpButton);
        AddHelpSection("HOVER LOOKUP",
            "Turn on item lookup and enable Automatically look up hovered items. Rest the pointer on an item for the full-name tooltip. The scanner reads that name first and can use the item’s short title and image if needed.");
        string click = _settings.ItemClickRequiresShift ? "Shift + left-click" : "left-click";
        AddHelpSection("CLICK, INSPECT AND SHORTCUT",
            $"Use {click} on an item, or point near the title of an open Inspect window. Press {_settings.ItemLookupHotkey} with Tarkov in focus to read the area around the cursor. Manual scan in 3 seconds gives you time to switch to Tarkov.");
        AddHelpSection("DISPLAY AND PRICES",
            "Choose the price beside the cursor, the detailed pinned panel, or both. The price uses the 24-hour flea estimate when available and the best trader estimate otherwise. " + PriceTextView.ValueLegend(_settings.ValueThresholds));
        AddHelpSection("VALUE COLOURS",
            "Open Value colours on Item Values to set the minimum for each colour. Red, orange and green use rubles per slot. Purple uses the total. Prices below the red minimum use grey. Save applies the amounts to all price displays.");
        AddHelpSection("OVERLAY SETTINGS",
            "Adjust cursor and pinned opacity on Item Values. In Overlay settings, choose text size, the pinned background, cursor duration and scan animation. Unlock the pinned panel to drag it, then lock it for click-through use. Reset panel position moves it back.");
        AddHelpSection("SCAN FEEDBACK",
            "The blue edges mean the scanner is reading. Amber means it is waiting for a retry, green means it identified the item, and red means it could not identify it. On a red result, try Inspect or save the scan for support.");
    }

    private void AmmoHelp_Click(object sender, RoutedEventArgs e)
    {
        OpenToolHelp("AMMO HELP", "Ammo", 1, AmmoHelpButton);
        AddHelpSection("START, CANCEL OR HIDE A SCAN",
            $"Choose Inventory or Market offers and use {_settings.Hotkey} with Tarkov in focus. The Scan button gives you three seconds to switch to the game. Press {_settings.Hotkey} again to cancel while reading or to hide finished highlights. The next scan takes a fresh screenshot.");
        AddHelpSection("INVENTORY",
            $"Open your stash or inventory with the ammo you want to scan visible. Green KEEP follows your saved penetration cutoff of {_settings.MinimumPenetration} or higher. Red SELL marks confidently confirmed rounds below the cutoff or with a saved sell override. Orange CHECK means the identity needs checking. Ammo preferences stores keep and sell overrides by round and calibre.");
        AddHelpSection("SELLING AMMO FROM BOXES",
            "On the trader Sell screen, open your ammo boxes and scan in Inventory mode. StashScanner compares cartridge images and uses clear prices and stack counts to help tell similar rounds apart. Check any orange highlights before selling.");
        AddHelpSection("MARKET OFFERS",
            "Open the flea market or trader offers to compare visible purchasable rounds within each calibre. Green marks the highest penetration, orange marks the middle and red marks the lowest. Ties share a colour. CHECK marks an unreadable identity. Grey marks locked or unconfirmed offers. The cutoff and saved overrides apply to Inventory.");
    }

    private void TraderHelp_Click(object sender, RoutedEventArgs e)
    {
        OpenToolHelp("TRADER-WATCH HELP", "Trader-watch", 2, TraderHelpButton);
        AddHelpSection("SYNC FROM GAME",
            $"Open Trading in Tarkov with every trader and countdown visible. Select Sync from game once and keep Trading visible through all {TraderSyncPassCount} passes. Green means all supported traders were confirmed. Amber shows a partial count, and red means none were confirmed.");
        AddHelpSection("START A REMINDER",
            "Choose a trader, leave the manual field empty to use a synced clock, and select Start countdown. If a clock is missing, type the countdown shown in game in hh:mm:ss format. Keep the app running for reminders, including when it is in the tray.");
        AddHelpSection("NOTIFICATIONS",
            "Choose whether to show a popup or play a sound. Set the popup duration and sound volume, then use Test notification to preview them. Enable Only notify while Tarkov is active to wait until the game is in focus before receiving restock reminders.");
    }

    private void Welcome_Click(object sender, RoutedEventArgs e) => ShowWelcomePage(() =>
    {
        SelectPage(SettingsPage);
        FocusAfterNavigation(WelcomeButton);
    });

    private void ShowWelcomePage(Action? backToSettings = null)
    {
        OpenInfoPage("Welcome to StashScanner!", "Back to settings", backToSettings);
        AddInfoText("Enjoying StashScanner? Help keep it free.", bold: true);
        AddInfoText("StashScanner is built independently and supported by the Tarkov community.");
        AddInfoText("Your contribution helps fund updates, maintenance and new features while keeping the essential tools free for everyone.");
        var patreon = AddInfoButton("Support StashScanner on Patreon ❤️", () => OpenWebLink(AppBranding.PatreonUrl));
        patreon.FontWeight = FontWeights.Bold;
        AddInfoButton("Buy me a Coffee!", () => OpenWebLink(AppBranding.BuyMeACoffeeUrl));
        AddInfoButton("Join us on Discord", OpenDiscordInvite);
        AddInfoButton("Tell a friend", () => ShowSharePage(() => ShowWelcomePage(backToSettings)));
        if (backToSettings is null)
            FocusAfterNavigation(_settings.ItemHomeMode switch { 1 => AmmoModeButton, 2 => TraderModeButton, KappaHomeMode => KappaModeButton, _ => ItemModeButton });
    }

    private void ShowSharePage(Action backToWelcome)
    {
        OpenInfoPage("TELL A FRIEND", "Back to welcome", backToWelcome);
        string invitation = AppBranding.ShareInvitation;
        var message = new TextBox
        {
            Text = invitation, IsReadOnly = true, TextWrapping = TextWrapping.Wrap,
            FontSize = 16, Margin = new Thickness(0, 0, 0, 8)
        };
        AutomationProperties.SetName(message, "Message to share");
        InfoBody.Children.Add(message);
        AddInfoButton("Copy invitation", () =>
        {
            try
            {
                Clipboard.SetText(invitation);
                ShowInfoStatus("Invitation copied.");
            }
            catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
            {
                ShowInfoStatus("Could not copy to the clipboard. Try again.");
            }
        }, primary: true);
    }

    private void AddHelpSection(string title, string text)
    {
        var label = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 4) };
        label.SetResourceReference(StyleProperty, "SectionLabel");
        InfoBody.Children.Add(label);
        if (text.Length > 0) AddInfoText(text);
    }

    private void AddInfoText(string text, bool bold = false)
    {
        InfoBody.Children.Add(new TextBlock
        {
            Text = text, TextWrapping = TextWrapping.Wrap, FontSize = 16,
            FontWeight = bold ? FontWeights.Bold : FontWeights.Normal, Margin = new Thickness(0, 0, 0, 10)
        });
    }

    private Button AddInfoButton(string text, Action action, bool primary = false)
    {
        var button = new Button
        {
            Content = text, Height = 34, Margin = new Thickness(0, 0, 0, 6),
            HorizontalContentAlignment = HorizontalAlignment.Left
        };
        button.SetResourceReference(StyleProperty, primary ? "SilverButton" : "NavigationButton");
        button.Click += (_, _) => action();
        InfoBody.Children.Add(button);
        return button;
    }

    private void OpenWebsiteBanner_Click(object sender, RoutedEventArgs e)
        => OpenWebLink(AppBranding.WebsiteBannerUrl);

    private void OpenWebLink(Uri uri)
    {
        try { Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true })?.Dispose(); }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            const string message = "Could not open the link.";
            if (InfoPage.IsVisible) ShowInfoStatus(message);
            else MessageBox.Show(this, message, AppBranding.DisplayName);
        }
    }

    private void OpenDiscordInvite()
    {
        try
        {
            using var registration = Registry.ClassesRoot.OpenSubKey(@"discord\shell\open\command");
            if (registration?.GetValue(null) is string command && !string.IsNullOrWhiteSpace(command))
            {
                Process.Start(new ProcessStartInfo(AppBranding.DiscordDesktopInvite) { UseShellExecute = true })?.Dispose();
                return;
            }
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error)) { }
        OpenWebLink(AppBranding.DiscordInviteUrl);
    }

    private void ShowInfoStatus(string message)
    {
        InfoActionStatus.Text = message;
        InfoActionStatus.Visibility = Visibility.Visible;
    }
}
