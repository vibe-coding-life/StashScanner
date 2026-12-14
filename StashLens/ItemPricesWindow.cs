using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using StashLens.Recognition;

namespace StashLens;

public sealed class ItemPricesWindow : Window
{
    internal readonly TextBox SearchBox=new() {Margin=new Thickness(0,8,0,10)};
    internal readonly DataGrid Table=new() {AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,SelectionMode=DataGridSelectionMode.Single};
    internal readonly TextBlock Status=new() {Foreground=AppTheme.Muted,TextWrapping=TextWrapping.Wrap,FontSize=14};
    internal readonly Button RefreshButton=new() {Content="Refresh item prices",Height=40,Margin=new Thickness(0,10,8,10)};
    internal readonly ProgressBar Progress=new() {Minimum=0,Maximum=100,Visibility=Visibility.Collapsed,Margin=new Thickness(0,6,0,8)};
    private readonly TextBlock _intro=new() {TextWrapping=TextWrapping.Wrap};
    private readonly TextBlock _details=new() {TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,10,0,0)};
    private ListCollectionView? _view;
    public ItemPricesWindow(ItemSnapshot snapshot,string hotkey,bool inspection,Func<Task> scan,Func<Task> refresh)
    {
        Title=$"{AppBranding.DisplayName} — item prices";Width=980;Height=690;MinWidth=650;MinHeight=420;Topmost=true;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;AppTheme.Apply(this);
        var layout=new DockPanel {Margin=new Thickness(22)};Content=layout;
        var header=new StackPanel();DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
        header.Children.Add(new TextBlock {Text="ITEM PRICES",FontFamily=(FontFamily)FindResource("HeadingFont"),FontSize=32,FontWeight=FontWeights.Bold});
        UpdateHint(hotkey,inspection);header.Children.Add(_intro);
        header.Children.Add(SearchBox);SearchBox.ToolTip="Search any item name";
        var actions=new WrapPanel();actions.Children.Add(RefreshButton);
        var scanButton=new Button {Content="Scan in 3 seconds",Height=40,Margin=new Thickness(0,10,0,10)};
        actions.Children.Add(scanButton);header.Children.Add(actions);header.Children.Add(Status);header.Children.Add(Progress);
        var footer=new StackPanel();DockPanel.SetDock(footer,Dock.Bottom);layout.Children.Add(footer);
        footer.Children.Add(_details);
        footer.Children.Add(new TextBlock {Text="PvP estimates from tarkov.dev · base item only. Attachments, contents, condition and fees are not valued. No automatic buying or selling.",TextWrapping=TextWrapping.Wrap,Foreground=AppTheme.Muted,FontSize=14,Margin=new Thickness(0,8,0,0)});
        layout.Children.Add(Table);
        void Column(string title,string member,string format="",double width=110)
            =>Table.Columns.Add(new DataGridTextColumn {Header=title,Binding=new Binding(member){StringFormat=format},SortMemberPath=member,Width=new DataGridLength(width)});
        Column("Item","Name","",320);Column("24h flea ₽","Market24h","{0:N0}");Column("Best trader ₽","TraderRubles","{0:N0}");
        Column("Trader","Trader");Column("₽ / slot","MarketPerSlot","{0:N0}");Column("Slots","Slots","",65);Column("Quote date","Updated","{0:yyyy-MM-dd}",115);
        SearchBox.TextChanged+=(_,_)=>_view?.Refresh();
        Table.SelectionChanged+=(_,_)=>{if(Table.SelectedItem is ItemQuote item) _details.Text=Describe(item);};
        RefreshButton.Click+=async(_,_)=>await refresh();scanButton.Click+=async(_,_)=>{scanButton.IsEnabled=false;try {await Task.Delay(3000);if(IsVisible) await scan();}finally{scanButton.IsEnabled=true;}};
        SetSnapshot(snapshot);
    }
    internal void UpdateHint(string hotkey,bool inspection)=>_intro.Text=$"{hotkey}: {(inspection?"read an Inspect title near your cursor":"rescan an item near your cursor")}. Left-click lookup and a movable panel are configurable in Settings.";
    internal void SetSnapshot(ItemSnapshot snapshot)
    {
        _view=new ListCollectionView(snapshot.Items.ToList());
        _view.SortDescriptions.Add(new("Name",ListSortDirection.Ascending));
        _view.Filter=o=>o is ItemQuote item&&(string.IsNullOrWhiteSpace(SearchBox.Text)||item.Name.Contains(SearchBox.Text,StringComparison.OrdinalIgnoreCase)||item.ShortName.Contains(SearchBox.Text,StringComparison.OrdinalIgnoreCase));
        Table.ItemsSource=_view;
        Status.Text=$"{snapshot.Items.Count:N0} items · cache fetched {snapshot.RetrievedAt.ToLocalTime():g}. Prices use each row’s quote date; refresh for newer data.";
    }
    internal static string Describe(ItemQuote item)
        =>$"{item.Name}\n24h flea: {item.MarketText} · Best trader: {item.TraderText}\n"
            +$"{item.Width} × {item.Height} slots · Quote: {(item.Updated==default?"unknown date":item.Updated.ToLocalTime().ToString("g"))}"
            +(item.Updated==default||DateTimeOffset.UtcNow-item.Updated>TimeSpan.FromDays(1)?" · OLD / UNDATED ESTIMATE":"")
            +(item.NoFlea?" · No flea listing":"");
}
