using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using StashLens.Models;
using StashLens.Recognition;

namespace StashLens;

public sealed class AmmoPreferencesWindow : Window
{
    private sealed class PreferenceRow(AmmoEntry entry, AmmoPreferenceMode mode)
    {
        public AmmoEntry Entry { get; }=entry;
        public AmmoPreferenceMode Mode { get; set; }=mode;
    }

    private readonly List<PreferenceRow> _rows;
    private readonly List<AmmoPreference> _unlistedPreferences;
    private readonly StackPanel _groups=new();
    private readonly TextBox _search=new() { Padding=new Thickness(8) };
    private readonly TextBlock _count=new() { Margin=new Thickness(0,8,0,8), Foreground=Brushes.LightGray };

    public List<AmmoPreference> Preferences { get; private set; }=new();

    public AmmoPreferencesWindow(AmmoCatalog catalog,IReadOnlyList<AmmoPreference>? existing)
    {
        Title=$"{AppBranding.DisplayName} · Ammo preferences";
        AppTheme.Apply(this);
        Width=680; Height=730; MinWidth=540; MinHeight=460;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        Topmost=true;

        var entries=catalog.Entries.Where(e=>!NonBallisticItems.IsExcluded(e)).GroupBy(e => (e.Code,e.Calibre)).Select(g => g.First())
            .OrderBy(e => e.Calibre,StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.Code,StringComparer.OrdinalIgnoreCase).ToArray();
        // Sanitize hand-edited settings and use the same key/conflict rules as recognition.
        var saved=AmmoPreferenceRules.Copy(existing);
        _rows=entries.Select(entry => new PreferenceRow(entry,
            AmmoPreferenceRules.Resolve(entry.Code,entry.Calibre,saved))).ToList();
        _unlistedPreferences=saved.Where(p => !entries.Any(e => SameAmmo(p,e))).ToList();

        var layout=new DockPanel { Margin=new Thickness(18) };
        Content=layout;
        var header=new StackPanel();
        header.Children.Add(new TextBlock
        {
            Text="AMMO PREFERENCES",FontSize=30,FontWeight=FontWeights.Bold,
            FontFamily=(FontFamily)FindResource("HeadingFont")
        });
        header.Children.Add(new TextBlock
        {
            Text="Whitelist keeps recognised ammo; blacklist sells only after identity checks. Uncertain ammo stays orange.",
            TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,4)
        });
        header.Children.Add(new TextBlock
        {
            Text="Default uses your penetration threshold. Changes apply to the next scan after saving.",
            TextWrapping=TextWrapping.Wrap,FontSize=12,Foreground=Brushes.LightGray,Margin=new Thickness(0,0,0,12)
        });
        header.Children.Add(new TextBlock { Text="Search name or calibre",Margin=new Thickness(0,0,0,4) });
        header.Children.Add(_search);
        header.Children.Add(_count);
        DockPanel.SetDock(header,Dock.Top);
        layout.Children.Add(header);

        var controls=new DockPanel { Margin=new Thickness(0,12,0,0) };
        var reset=MakeButton("Reset all to default");
        reset.Click+=(_,_) =>
        {
            foreach (var row in _rows) row.Mode=AmmoPreferenceMode.Default;
            _unlistedPreferences.Clear();
            RefreshGroups();
        };
        DockPanel.SetDock(reset,Dock.Left);
        controls.Children.Add(reset);
        var actions=new StackPanel { Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right };
        var cancel=MakeButton("Cancel");
        cancel.IsCancel=true;
        var save=MakeButton("Save");
        save.IsDefault=true;
        save.Click+=(_,_) =>
        {
            Preferences=_rows.Where(r => r.Mode!=AmmoPreferenceMode.Default)
                .Select(r => new AmmoPreference(r.Entry.Code,r.Entry.Calibre,r.Mode))
                .Concat(_unlistedPreferences).ToList();
            DialogResult=true;
        };
        actions.Children.Add(cancel);
        actions.Children.Add(save);
        controls.Children.Add(actions);
        DockPanel.SetDock(controls,Dock.Bottom);
        layout.Children.Add(controls);
        layout.Children.Add(new ScrollViewer
        {
            Content=_groups,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled
        });

        _search.TextChanged+=(_,_) => RefreshGroups();
        RefreshGroups();
    }

    private static bool SameAmmo(AmmoPreference preference,AmmoEntry entry) =>
        AmmoCatalog.Normalize(preference.Code)==AmmoCatalog.Normalize(entry.Code)
        && string.Equals(preference.Calibre,entry.Calibre,StringComparison.Ordinal);

    private static Button MakeButton(string text) => new()
    {
        Content=text,Padding=new Thickness(12,7,12,7),Margin=new Thickness(3),
        Style=(Style)System.Windows.Application.Current.FindResource(typeof(Button))
    };

    private void RefreshGroups()
    {
        var query=_search.Text.Trim();
        var visible=_rows.Where(r => query.Length==0
            || $"{r.Entry.Calibre} {r.Entry.Code}".Contains(query,StringComparison.OrdinalIgnoreCase)).ToArray();
        _groups.Children.Clear();
        foreach (var group in visible.GroupBy(r => r.Entry.Calibre))
        {
            var items=new StackPanel();
            foreach (var row in group)
            {
                var layout=new Grid { Margin=new Thickness(8,5,8,5) };
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(1,GridUnitType.Star) });
                layout.ColumnDefinitions.Add(new ColumnDefinition { Width=new GridLength(140) });
                var label=new TextBlock
                {
                    Text=$"{row.Entry.Calibre} {row.Entry.Code} · "
                        +(row.Entry.PenetrationDisputed ? "Pen unverified" : $"Pen {row.Entry.Penetration}"),
                    TextWrapping=TextWrapping.Wrap,VerticalAlignment=VerticalAlignment.Center,
                    Margin=new Thickness(0,0,10,0)
                };
                layout.Children.Add(label);
                var choice=new ComboBox
                {
                    ItemsSource=Enum.GetValues<AmmoPreferenceMode>(),SelectedItem=row.Mode,
                    Padding=new Thickness(6),VerticalAlignment=VerticalAlignment.Center
                };
                choice.SelectionChanged+=(_,_) =>
                {
                    if (choice.SelectedItem is AmmoPreferenceMode mode) row.Mode=mode;
                    RefreshCount(visible.Length);
                };
                Grid.SetColumn(choice,1);
                layout.Children.Add(choice);
                items.Children.Add(layout);
            }
            _groups.Children.Add(new Expander
            {
                Header=$"{group.Key} · {group.Count()} rounds",Content=items,IsExpanded=true,
                Padding=new Thickness(6),Margin=new Thickness(0,0,0,6),
                Background=new SolidColorBrush(Color.FromArgb(215,31,39,33))
            });
        }
        RefreshCount(visible.Length);
    }

    private void RefreshCount(int visible) => _count.Text=
        $"{visible} of {_rows.Count} rounds · {_rows.Count(r => r.Mode!=AmmoPreferenceMode.Default)+_unlistedPreferences.Count} custom rules";
}
