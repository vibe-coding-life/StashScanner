using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StashLens.Models;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    // Invoked only by --ui-check. Exercises the real WPF controls offline, with
    // original settings bytes restored even if a check fails. No capture/hotkeys.
    internal async Task RunUiChecksAsync(string evidenceDirectory)
    {
        Directory.CreateDirectory(evidenceDirectory);
        byte[]? saved=File.Exists(AppSettings.SettingsFile)?File.ReadAllBytes(AppSettings.SettingsFile):null;
        var checks=new List<string>();
        void Require(bool condition,string message)
        { if(!condition) throw new InvalidDataException("UI check failed: "+message);checks.Add(message); }
        try
        {
            Require(InfoPage.IsVisible && InfoTitle.Text == "Welcome to StashScanner!" && !HomePage.IsVisible,
                "The app opens with the new Welcome heading");
            var welcomeCopy = InfoBody.Children.OfType<TextBlock>().ToArray();
            Require(welcomeCopy.Length == 3 && welcomeCopy[0].Text == "Enjoying StashScanner? Help keep it free."
                && welcomeCopy[0].FontWeight == FontWeights.Bold
                && welcomeCopy[1].Text == "StashScanner is built independently and supported by the Tarkov community."
                && welcomeCopy[2].Text == "Your contribution helps fund updates, maintenance and new features while keeping the essential tools free for everyone.",
                "Welcome shows the support heading and two separate paragraphs");
            var welcomeActions = InfoBody.Children.OfType<Button>().Select(button => button.Content);
            Require(welcomeActions.SequenceEqual(["Support StashScanner on Patreon ❤️", "Buy me a Coffee!", "Join us on Discord", "Tell a friend"])
                && AppBranding.PatreonUrl.AbsoluteUri == "https://patreon.stashscanner.com/"
                && AppBranding.BuyMeACoffeeUrl.AbsoluteUri == "https://buymeacoffee.com/stashscanner",
                "Welcome shows both support links above Discord and Tell a friend");
            Require(Title==$"StashScanner {AppBranding.VersionLabel} Beta"&&FooterVersion.Text==AppBranding.VersionLabel&&Grid.GetColumn(FooterVersion)>Grid.GetColumn(GoonStatus),
                "The title and footer use the same clean version on the requested sides of the footer");
            FitCurrentMonitor();
            double monitorHeight=Math.Floor(System.Windows.Forms.Screen.FromHandle(_handle).WorkingArea.Height/CurrentDpiScale());
            Require(Width==CompactWidth&&MinWidth==CompactWidth&&MaxWidth==CompactWidth&&Height<=OpeningHeight&&Height<=MaxHeight&&MaxHeight<=monitorHeight,
                "The main window locks its width and opens compact within the monitor work area");
            Require(!SettingsPage.IsVisible&&SettingsPage.ExtentHeight>SettingsPage.ViewportHeight,
                "The long Settings page contributes its full height while Welcome is visible");
            if(monitorHeight>OpeningHeight&&SettingsPage.ExtentHeight>OpeningHeight)
                Require(MaxHeight>OpeningHeight,"The window can grow beyond its opening height on a taller display");
            bool maximizeHandled=false;
            WindowProc(_handle,Native.WM_SYSCOMMAND,Native.SC_MAXIMIZE,0,ref maximizeHandled);
            Require(maximizeHandled,"The native maximize command cannot stretch the window");
            LayoutSurface(364,581);
            double firstGap = welcomeCopy[1].TranslatePoint(new Point(), welcomeCopy[0]).Y - welcomeCopy[0].ActualHeight;
            double secondGap = welcomeCopy[2].TranslatePoint(new Point(), welcomeCopy[1]).Y - welcomeCopy[1].ActualHeight;
            Require(firstGap > 0 && Math.Abs(firstGap - secondGap) <= 1, "The two gaps in the Welcome support text match");
            var bannerCenter = WebsiteBanner.TranslatePoint(new Point(WebsiteBanner.ActualWidth / 2, 0), WindowSurface);
            var navigationTop = ToolNavigation.TranslatePoint(new Point(0, 0), WindowSurface).Y;
            Require(WebsiteBanner.IsVisible && Math.Abs(bannerCenter.X - WindowSurface.ActualWidth / 2) <= 1
                && bannerCenter.Y + WebsiteBanner.ActualHeight <= navigationTop,
                "The website banner is centred above the tool navigation");
            Require(WebsiteBannerImage.Source is BitmapSource { PixelWidth: > 0, PixelHeight: > 0 }
                && WebsiteBanner.Focusable && AutomationProperties.GetName(WebsiteBanner) == "Open StashScanner website"
                && AppBranding.WebsiteBannerUrl.AbsoluteUri == "http://stashscanner.com/",
                "The bundled PNG loads as an accessible website button with the requested destination");
            Require(WebsiteBannerImage.Source is BitmapSource { PixelWidth: 648, PixelHeight: 216 }
                && RenderOptions.GetBitmapScalingMode(WebsiteBannerImage) == BitmapScalingMode.HighQuality,
                "The banner uses the prefiltered PNG and high-quality scaling");
            Render("welcome.png",1);
            ClickInfoButton("Tell a friend");UpdateLayout();
            var invitation = InfoBody.Children.OfType<TextBox>().Single();
            Require(InfoTitle.Text == "TELL A FRIEND" && InfoBackTop.IsVisible
                && invitation.IsReadOnly && invitation.Text == AppBranding.ShareInvitation
                && invitation.Text.EndsWith("https://stashscanner.com/", StringComparison.Ordinal),
                "Tell a friend opens a copyable invitation and a way back to Welcome");
            InfoBackTop.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            ItemModeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            Require(ValueHomePage.IsVisible && !InfoPage.IsVisible, "The navigation under the banner opens Item Values from Welcome");
            var helpPages=new[]{(Mode:0, Tool:ValueHomePage, Button:ItemHelpButton, Title:"ITEM VALUES HELP", File:"item-values"),
                (Mode:1, Tool:HomePage, Button:AmmoHelpButton, Title:"AMMO HELP", File:"ammo"),
                (Mode:2, Tool:TraderHomePage, Button:TraderHelpButton, Title:"TRADER-WATCH HELP", File:"trader-watch"),
                (Mode:KappaHomeMode, Tool:KappaHomePage, Button:KappaHelpButton, Title:"KAPPA HELP", File:"kappa")};
            foreach(var help in helpPages)
            {
                ShowHomeMode(help.Mode);help.Tool.ScrollToTop();UpdateLayout();
                Render($"{help.File}-tool.png",1);
                help.Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
                Require(InfoPage.IsVisible&&InfoTitle.Text==help.Title&&!help.Tool.IsVisible&&InfoBackTop.IsVisible&&InfoBackBottom.IsVisible
                    &&AutomationProperties.GetName(InfoBackTop).StartsWith("Back to "),$"{help.Title} opens in the app with accessible return buttons");
                Render($"{help.File}-help.png",1);
                InfoPage.ScrollToBottom();UpdateLayout();
                Render($"{help.File}-help-bottom.png",1);
                InfoBackBottom.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
                Require(help.Tool.IsVisible&&!InfoPage.IsVisible,"The bottom help button returns to its originating tool");
            }
            ShowHomeMode(1);
            ScanTargetBox.SelectedIndex=0;
            UpdateLayout();
            var font=(FontFamily)FindResource("CondensedFont");
            Require(new Typeface(font,FontStyles.Normal,FontWeights.Normal,FontStretches.Normal).TryGetGlyphTypeface(out var glyph)
                && glyph.FamilyNames.Values.Any(n=>n.Contains("Barlow",StringComparison.Ordinal)),"Bundled Barlow font resolves without an installed font");
            Require(new Typeface(HomeHeading.FontFamily,FontStyles.Normal,FontWeights.Bold,FontStretches.Normal).TryGetGlyphTypeface(out var headingGlyph)
                && headingGlyph.Weight==FontWeights.Bold,"Heading resolves the actual bundled bold face");
            Require(Icon is not null,"New application icon loads");
            Require(HomePage.IsVisible && !SettingsPage.IsVisible,"The Ammo tool opens from the app navigation");
            Require(Topmost,"Home remains topmost");

            // Use events on the actual controls, not a duplicate view-model oracle.
            HotkeyBox.SelectedIndex=3;
            Require(_settings.Hotkey=="F9" && AppSettings.Load().Hotkey=="F9","Changing hotkey persists F9");
            Require(ScanHotkey.Text=="F9" && ShortcutDescription.Text.Contains("F9")
                && ScanIntroduction.Text.Contains("F9") && OverlayInstructions.Text.StartsWith("F9"),"All shortcut labels follow F9");
            ThresholdBox.Text="35";
            Require(SaveHomeThreshold() && AppSettings.Load().MinimumPenetration==35,"Inclusive 35 rule persists");
            Require(CutoffDescription.Text.EndsWith("=> 35"),"UI uses requested literal => 35");
            ThresholdBox.Text="121";
            Require(!SaveHomeThreshold() && _settings.MinimumPenetration==35 && ThresholdError.Visibility==Visibility.Visible,"Out-of-range rule is rejected without replacing saved 35");
            ThresholdBox.Text="35";SaveHomeThreshold();
            StepThreshold(1);Require(_settings.MinimumPenetration==36,"Threshold up control saves next value");
            StepThreshold(-1);Require(_settings.MinimumPenetration==35,"Threshold down control saves previous value");

            var layouts=new List<object>();
            foreach(int scale in new[]{100,125,150,200})
            {
                // Equivalent work-area DIP sizes plus real raster output at each
                // pixel density. This is layout/render evidence, not live OS DPI.
                LayoutSurface(364,Math.Min(620,1040*100d/scale-24)-39);
                Require(HomePage.ViewportWidth >= 320 && HomePage.ViewportHeight > 240,
                    $"Usable viewport under the banner at {scale}% equivalent work area");
                Require(HomeContent.ActualWidth<=HomePage.ViewportWidth+1,$"No horizontal overflow at {scale}%");
                HomePage.ScrollToTop();UpdateLayout();
                Render($"home-{scale}.png",scale/100d);
                layouts.Add(new {Scale=scale,Width=WindowSurface.ActualWidth,Height=WindowSurface.ActualHeight,
                    HomePage.ViewportWidth,HomePage.ViewportHeight,HomePage.ScrollableHeight});
                if(scale==100) Require(Width==CompactWidth&&ScanButton.ActualHeight<=44,"Compact Ammo tool uses the established width and scan button height");
                HomePage.ScrollToBottom();UpdateLayout();
                Require(HomePage.VerticalOffset>=HomePage.ScrollableHeight-1,$"Home footer reachable at {scale}%");
                HomePage.ScrollToTop();
            }
            LayoutSurface(MinWidth-16,361);
            Require(HomeContent.ActualWidth<=HomePage.ViewportWidth+1,"Minimum window width does not overflow horizontally");
            Render("home-small.png",1);
            LayoutSurface(364,581);
            OpenSettingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));UpdateLayout();
            Require(SettingsPage.IsVisible && !HomePage.IsVisible,"Settings navigation works");
            AdvancedSettings.IsExpanded=true;UpdateLayout();
            Require(ShowPricesBox.IsVisible && RefreshAmmoDataButton.IsVisible && SlotSizeBox.IsVisible,"Existing price, data and advanced tools remain reachable");
            Render("settings.png",1);
            SettingsPage.ScrollToBottom();UpdateLayout();Render("settings-bottom.png",1);
            BackHome_Click(this,new RoutedEventArgs());UpdateLayout();
            Require(HomePage.IsVisible && !SettingsPage.IsVisible,"Back returns to Home");
            foreach(var mode in new[]{OverlayMode.Red,OverlayMode.RedGreen,OverlayMode.RedGreenOrange,OverlayMode.Off})
            {
                _overlayMode=mode;UpdateScanAction();
                string expected=mode switch {OverlayMode.Red=>"HIDE HIGHLIGHTS",OverlayMode.RedGreen=>"HIDE HIGHLIGHTS",OverlayMode.RedGreenOrange=>"HIDE HIGHLIGHTS",_=>"SCAN INVENTORY"};
                Require(ScanActionLabel.Text==expected,$"Scan button describes {mode} cycle action");
            }
            var complete=new ScanSummary([],3,1,Results:[
                new(new System.Drawing.Rectangle(20,20,63,63),AmmoDecision.Keep,"M80","7.62x51",43,.99,false,"test",[],[]),
                new(new System.Drawing.Rectangle(90,20,63,63),AmmoDecision.Sell,"Warmage","5.56x45",3,.99,false,"test",[],[]),
                new(new System.Drawing.Rectangle(160,20,63,63),AmmoDecision.Unknown,null,null,null,0,false,"test",[],[])],Keep:1,Sell:1);
            CompleteInventoryScan(complete,new(0,0,1000,750));
            Require(_overlayMode==OverlayMode.RedGreenOrange&&_overlay is not null&&ScanActionLabel.Text=="HIDE HIGHLIGHTS","Completing an inventory scan immediately shows all recommendation colours");
            await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ContextIdle);
            Require(_overlay is not null&&((Canvas)_overlay.Content).Children.OfType<System.Windows.Shapes.Rectangle>().Count()==3,"The completed inventory overlay actually draws KEEP, SELL and CHECK together");
            await ToggleOverlayAsync();
            Require(_overlayMode==OverlayMode.Off&&_overlay is null&&_lastScan is null,"The next actual inventory toggle clears every highlight and cached scan");
            await CheckPriceCaptureAsync(evidenceDirectory,Require);
            await CheckLiveItemPathAsync(evidenceDirectory,Require);
            await CheckUserItemFramesAsync(evidenceDirectory,Require);
            await CheckCollectorAsync(evidenceDirectory,Require);
            await CheckToolsAsync(evidenceDirectory,Require);
            await CheckTraderWatchAsync(evidenceDirectory,Require);
            await CheckCurrentUserFramesAsync(evidenceDirectory,Require);
            await CheckMarketAsync(evidenceDirectory,Require);
            await CheckMarketRecoveryAsync(evidenceDirectory,Require);
            await CheckMarketComponentsAsync(evidenceDirectory,Require);
            await CheckSharedWindowsAsync(evidenceDirectory,Require);
            await CheckScanProgressAsync(evidenceDirectory,Require,()=>Render("scan-progress.png",1));
            File.WriteAllText(Path.Combine(evidenceDirectory,"ui-checks.json"),JsonSerializer.Serialize(new
            {
                Version=AppBranding.BuildVersion,Checks=checks,Passed=checks.Count,Layouts=layouts,
                Limits="WPF layout/render checks at equivalent work-area sizes; not live OS DPI, game capture, click-through or security-policy acceptance."
            },new JsonSerializerOptions {WriteIndented=true}));
        }
        catch (Exception error)
        {
            File.WriteAllText(Path.Combine(evidenceDirectory, "ui-check-failure.txt"), error.ToString());
            Render("ui-failure.png",1,false);
            throw;
        }
        finally
        {
            if(saved is not null) {Directory.CreateDirectory(Path.GetDirectoryName(AppSettings.SettingsFile)!);File.WriteAllBytes(AppSettings.SettingsFile,saved);}
            else if(File.Exists(AppSettings.SettingsFile)) File.Delete(AppSettings.SettingsFile);
        }

        void ClickInfoButton(string label)
            =>InfoBody.Children.OfType<Button>().Single(button=>Equals(button.Content,label)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));

        void LayoutSurface(double width,double height)
        {
            // The CI desktop itself may be 768px high. Fix the actual WPF root's
            // size rather than asking its native window to exceed that desktop.
            WindowSurface.Width=width;WindowSurface.Height=height;
            WindowSurface.Measure(new Size(width,height));
            WindowSurface.Arrange(new Rect(0,0,width,height));
            WindowSurface.UpdateLayout();
        }

        void Render(string file,double density,bool checkComplete=true)
        {
            // Clear a layout clip imposed by the runner's smaller native client
            // rectangle after the global layout pass. Render the full sized root.
            WindowSurface.Arrange(new Rect(0,0,WindowSurface.ActualWidth,WindowSurface.ActualHeight));
            var image=new RenderTargetBitmap((int)Math.Ceiling(WindowSurface.ActualWidth*density),
                (int)Math.Ceiling(WindowSurface.ActualHeight*density),96*density,96*density,PixelFormats.Pbgra32);
            image.Render(WindowSurface);
            var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(image));
            using var output=File.Create(Path.Combine(evidenceDirectory,file));encoder.Save(output);
            if(checkComplete)
            {
                var pixel=new byte[4];image.CopyPixels(new Int32Rect(image.PixelWidth/2,image.PixelHeight-2,1,1),pixel,4,0);
                Require(pixel[3]>0,$"Full WPF surface rendered through bottom edge: {file}");
            }
        }
    }
}
