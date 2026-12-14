using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using StashLens.Recognition;

namespace StashLens;

internal sealed class ItemValueThresholdsWindow : Window
{
    private readonly TextBox _red, _orange, _green, _purple;
    private readonly TextBlock _error = new()
    {
        TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed,
        Foreground = PriceStatusEdges.ValueBrush(ItemValueBand.Low), Margin = new Thickness(0, 6, 0, 0)
    };

    internal ItemValueThresholds Thresholds { get; private set; }

    internal ItemValueThresholdsWindow(ItemValueThresholds current)
    {
        Thresholds = current;
        Title = "Value colours";
        Width = 336;
        MaxHeight = 400;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        Topmost = true;
        AppTheme.Apply(this);

        var form = new StackPanel { Margin = new Thickness(16) };
        Content = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        form.Children.Add(new TextBlock
        {
            Text = "Set the minimum price for each colour. Purple takes priority. Prices below the red minimum use grey.",
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10)
        });
        _red = AddThreshold(form, "Red · ₽ per slot", ItemValueBand.Low);
        _orange = AddThreshold(form, "Orange · ₽ per slot", ItemValueBand.Medium);
        _green = AddThreshold(form, "Green · ₽ per slot", ItemValueBand.High);
        _purple = AddThreshold(form, "Purple · ₽ total", ItemValueBand.VeryHigh);
        AutomationProperties.SetLiveSetting(_error, AutomationLiveSetting.Assertive);
        form.Children.Add(_error);

        var buttons = new UniformGrid { Columns = 3, Margin = new Thickness(0, 10, 0, 0) };
        var defaults = new Button { Content = "Defaults", Margin = new Thickness(0, 0, 4, 0) };
        defaults.Click += (_, _) => ShowThresholds(ItemValueThresholds.Default);
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(2, 0, 2, 0) };
        var save = new Button { Content = "Save", IsDefault = true, Margin = new Thickness(4, 0, 0, 0) };
        save.SetResourceReference(StyleProperty, "SilverButton");
        save.Click += (_, _) => SaveThresholds();
        buttons.Children.Add(defaults);
        buttons.Children.Add(cancel);
        buttons.Children.Add(save);
        form.Children.Add(buttons);
        ShowThresholds(current);
        Loaded += (_, _) => { _red.Focus(); _red.SelectAll(); };
    }

    private static TextBox AddThreshold(Panel form, string label, ItemValueBand band)
    {
        var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var input = new TextBox { Width = 108, MaxLength = 16, TextAlignment = TextAlignment.Right };
        AutomationProperties.SetName(input, label);
        DockPanel.SetDock(input, Dock.Right);
        row.Children.Add(input);
        row.Children.Add(new TextBlock { Text = label, Foreground = PriceStatusEdges.ValueBrush(band), VerticalAlignment = VerticalAlignment.Center });
        form.Children.Add(row);
        return input;
    }

    private void ShowThresholds(ItemValueThresholds limits)
    {
        _red.Text = limits.RedPerSlot.ToString(CultureInfo.CurrentCulture);
        _orange.Text = limits.OrangePerSlot.ToString(CultureInfo.CurrentCulture);
        _green.Text = limits.GreenPerSlot.ToString(CultureInfo.CurrentCulture);
        _purple.Text = limits.PurpleTotal.ToString(CultureInfo.CurrentCulture);
        _error.Visibility = Visibility.Collapsed;
    }

    private static bool TryAmount(TextBox input, out int amount) =>
        int.TryParse(input.Text, NumberStyles.Integer | NumberStyles.AllowThousands, CultureInfo.CurrentCulture, out amount);

    private void SaveThresholds()
    {
        if (!TryAmount(_red, out int red) || !TryAmount(_orange, out int orange)
            || !TryAmount(_green, out int green) || !TryAmount(_purple, out int purple))
        {
            ShowError("Enter a whole ruble amount for each colour.");
            return;
        }

        var limits = new ItemValueThresholds(red, orange, green, purple);
        if (!limits.IsValid)
        {
            ShowError("Enter increasing slot prices for red, orange and green, starting at ₽0 or more. Purple must be at least ₽1.");
            return;
        }

        Thresholds = limits;
        DialogResult = true;
    }

    private void ShowError(string text)
    {
        _error.Text = text;
        _error.Visibility = Visibility.Visible;
    }
}
