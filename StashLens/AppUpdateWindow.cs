using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using StashLens.Recognition;

namespace StashLens;

internal sealed class AppUpdateWindow : Window
{
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12) };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };
    private readonly ProgressBar _progress = new() { Minimum = 0, Maximum = 100, Height = 12, Visibility = Visibility.Collapsed };
    private bool _installing;

    internal Button UpdateButton { get; } = new() { Content = "Update and restart", IsDefault = true };
    internal Button SkipButton { get; } = new() { Content = "Skip this time" };
    internal Button ExitButton { get; } = new() { Content = "Exit StashScanner" };

    internal AppUpdateWindow(AppRelease release, AppUpdateState state,
        Func<Action<string>, IProgress<double>, Task<bool>> install)
    {
        Title = "StashScanner update";
        Width = 360;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Topmost = true;
        AppTheme.Apply(this);
        var layout = new StackPanel { Margin = new Thickness(18) };
        Content = layout;
        layout.Children.Add(new TextBlock
        {
            Text = $"StashScanner {release.Version} is available.",
            FontSize = 18, FontWeight = FontWeights.Bold, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        });
        layout.Children.Add(_details);
        layout.Children.Add(_progress);
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        layout.Children.Add(_status);
        UpdateButton.SetResourceReference(StyleProperty, "SilverButton");
        foreach (var button in new[] { UpdateButton, SkipButton, ExitButton })
        {
            button.Height = 34;
            button.Margin = new Thickness(0, 6, 0, 0);
            layout.Children.Add(button);
        }
        void RefreshSkips()
        {
            int remaining = state.SkipsRemaining;
            SkipButton.Visibility = remaining > 0 ? Visibility.Visible : Visibility.Collapsed;
            string policy = remaining > 0
                ? $"Skips remaining on this version: {remaining}."
                : "Update to continue using StashScanner.";
            _details.Text = $"Download {release.Bytes / 1048576d:0.0} MB and restart. {policy}";
        }
        RefreshSkips();
        SkipButton.Click += (_, _) =>
        {
            try
            {
                if (state.TrySkip()) DialogResult = true;
                else RefreshSkips();
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                _status.Text = "Could not record the skip. Update or exit.";
            }
        };
        ExitButton.Click += (_, _) => DialogResult = false;
        UpdateButton.Click += async (_, _) =>
        {
            _installing = true;
            UpdateButton.IsEnabled = SkipButton.IsEnabled = ExitButton.IsEnabled = false;
            _progress.Value = 0;
            _progress.Visibility = Visibility.Visible;
            bool completed = await install(message => _status.Text = message,
                new Progress<double>(value => _progress.Value = value));
            _installing = false;
            if (completed) { DialogResult = false; return; }
            _progress.Visibility = Visibility.Collapsed;
            UpdateButton.IsEnabled = SkipButton.IsEnabled = ExitButton.IsEnabled = true;
            RefreshSkips();
        };
        Closing += (_, e) => { if (_installing) e.Cancel = true; };
    }
}
