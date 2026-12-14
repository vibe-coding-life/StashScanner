using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using StashLens.Recognition;

namespace StashLens;

public sealed class AmmoLibraryWindow:Window
{
    internal sealed class Row : INotifyPropertyChanged
    {
        public required LibraryRound Facts {get;init;}
        private ImageSource? _photo;
        private bool _photoLoaded;
        public Func<ImageSource?>? PhotoLoader {get;init;}
        public ImageSource? Photo {get {if(!_photoLoaded) {_photo=PhotoLoader?.Invoke();_photoLoaded=true;}return _photo;}}
        private ToolTip? _photoTooltip;
        public object PhotoTooltip
        {
            get
            {
                if(Photo is null) return "No item-specific source image is available.";
                if(_photoTooltip is not null) return _photoTooltip;
                var preview=new Image {Source=Photo,Width=256,Height=256};
                RenderOptions.SetBitmapScalingMode(preview,BitmapScalingMode.HighQuality);
                var content=new StackPanel();content.Children.Add(preview);
                content.Children.Add(new TextBlock {Text=Facts.FullName,TextWrapping=TextWrapping.Wrap,MaxWidth=256,Foreground=AppTheme.Mist});
                return _photoTooltip=new ToolTip {Content=content,Background=new SolidColorBrush(Color.FromRgb(25,31,27)),Padding=new Thickness(8)};
            }
        }
        public string GradeDescription {get;private set;}="No verified effectiveness grade";
        public string Code=>Facts.Code;
        public string Calibre=>Facts.Calibre;
        public double? PenValue {get;init;}
        public double? DamageValue=>Number(Facts.Stats,"damage");
        public double? SpeedValue=>Number(Facts.Stats,"initialSpeed");
        public double? PriceValue=>Number(Facts.Market,"avg24hPrice");
        public int? GradeValue {get;private set;}
        public string Pen=>PenValue is null?"N/A":Display(PenValue);
        public string Damage=>Display(DamageValue);
        public string Speed=>Display(SpeedValue);
        public string Price=>Display(PriceValue);
        public string Grade {get;private set;}="—";
        public Brush GradeBrush {get;private set;}=Brushes.Transparent;
        public event PropertyChangedEventHandler? PropertyChanged;
        public void UpdateGrade(ArmorRatingBadge? rating)
        {
            GradeValue=rating?.Grade;Grade=rating?.Text??"—";GradeDescription=rating?.Description??"No verified effectiveness grade";
            string[] tints={"#663C35","#704736","#785638","#74623F","#606746","#51684A","#42654B"};
            GradeBrush=rating is null?Brushes.Transparent:new SolidColorBrush((Color)ColorConverter.ConvertFromString(tints[rating.Grade]));
            PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(null));
        }
        private static double? Number(JsonElement data,string name)=>data.ValueKind==JsonValueKind.Object
            && data.TryGetProperty(name,out var value) && value.ValueKind==JsonValueKind.Number && value.TryGetDouble(out double number) && double.IsFinite(number)?number:null;
        private static string Display(double? value)=>value?.ToString("0.##",CultureInfo.InvariantCulture)??"—";
    }

    internal readonly DataGrid Table;
    internal readonly TextBox SearchBox=new() {Width=280,Margin=new Thickness(0,0,18,8)};
    internal readonly ComboBox ArmorClasses;
    private readonly ListCollectionView _view;
    private readonly Row[] _rows;
    private readonly List<(string Member,ListSortDirection Direction)> _sorts=[];
    internal IReadOnlyList<Row> VisibleRows=>_view.Cast<Row>().ToArray();

    public AmmoLibraryWindow(AmmoLibrary library,int armorClass)
    {
        var included=library.Snapshot.Items.Where(i=>i.PenetrationApplicable).Select(i=>i.ItemId).ToHashSet(StringComparer.Ordinal);
        var gallery=new ArtworkGallery(library);
        Title=$"{AppBranding.DisplayName} — ammo library ({included.Count} identities)";
        Topmost=true;Width=1100;Height=820;MinWidth=640;MinHeight=420;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;AppTheme.Apply(this);
        var layout=new DockPanel {Margin=new Thickness(22)};Content=layout;
        var header=new StackPanel();
        header.Children.Add(new TextBlock {Text="AMMO LIBRARY",FontFamily=(FontFamily)FindResource("HeadingFont"),FontSize=32,FontWeight=FontWeights.Bold});
        header.Children.Add(new TextBlock {Text=$"PvP snapshot {library.CapturedAt:yyyy-MM-dd} · offline photos and stats · prices are dated averages",
            Foreground=AppTheme.Muted,FontSize=14,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,3,0,16)});
        var controls=new WrapPanel();
        var searchGroup=new StackPanel();searchGroup.Children.Add(new TextBlock {Text="Search name or calibre",Margin=new Thickness(0,0,0,4)});
        searchGroup.Children.Add(SearchBox);controls.Children.Add(searchGroup);
        var classGroup=new StackPanel();classGroup.Children.Add(new TextBlock {Text="Effectiveness against armour class",Margin=new Thickness(0,0,0,4)});
        ArmorClasses=new ComboBox {ItemsSource=Enumerable.Range(1,6).ToArray(),SelectedItem=armorClass,Width=85,HorizontalAlignment=HorizontalAlignment.Left};
        classGroup.Children.Add(ArmorClasses);controls.Children.Add(classGroup);header.Children.Add(controls);
        var count=new TextBlock {Foreground=AppTheme.Muted,FontSize=14,Margin=new Thickness(0,3,0,10)};header.Children.Add(count);
        DockPanel.SetDock(header,Dock.Top);layout.Children.Add(header);
        var details=new TextBox {IsReadOnly=true,AcceptsReturn=true,Height=145,TextWrapping=TextWrapping.NoWrap,
            FontFamily=new FontFamily("Consolas"),FontSize=12,
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            Text="Select a round to see its captured stats and sources."};
        var detailPanel=new Expander {Header="Round details & sources",Content=details,Margin=new Thickness(0,10,0,0)};
        DockPanel.SetDock(detailPanel,Dock.Bottom);layout.Children.Add(detailPanel);
        var legend=new TextBlock {Text="Tier 1 = weakest · Tier 7 = strongest against the selected armour class. Your penetration rule still decides KEEP / SELL.",
            Foreground=AppTheme.Muted,FontSize=14,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,8,0,0)};
        DockPanel.SetDock(legend,Dock.Bottom);layout.Children.Add(legend);
        _rows=library.Rounds.Where(round=>included.Contains(round.ItemId)).Select(round=>new Row {
            Facts=round,PhotoLoader=()=>gallery.Load(round.ItemId),PenValue=round.Penetration
        }).ToArray();
        _view=new ListCollectionView(_rows);
        _view.Filter=item=>item is Row row && (SearchBox.Text.Trim().Length==0
            || (row.Code+" "+row.Calibre+" "+row.Facts.FullName).Contains(SearchBox.Text.Trim(),StringComparison.OrdinalIgnoreCase));
        Table=new DataGrid {AutoGenerateColumns=false,IsReadOnly=true,CanUserAddRows=false,CanUserSortColumns=true,
            SelectionMode=DataGridSelectionMode.Single,EnableRowVirtualization=true,RowHeight=76,ItemsSource=_view};
        var image=new FrameworkElementFactory(typeof(Image));image.SetBinding(Image.SourceProperty,new Binding(nameof(Row.Photo)));
        image.SetValue(Image.WidthProperty,64d);image.SetValue(Image.HeightProperty,64d);
        image.SetValue(RenderOptions.BitmapScalingModeProperty,BitmapScalingMode.HighQuality);
        image.SetBinding(FrameworkElement.ToolTipProperty,new Binding(nameof(Row.PhotoTooltip)));
        var photoCell=new FrameworkElementFactory(typeof(Grid));photoCell.AppendChild(image);
        var missing=new FrameworkElementFactory(typeof(TextBlock)) {Name="NoArtwork"};
        missing.SetValue(TextBlock.TextProperty,"Image unavailable");missing.SetValue(TextBlock.FontSizeProperty,11d);
        missing.SetValue(TextBlock.TextWrappingProperty,TextWrapping.Wrap);missing.SetValue(TextBlock.TextAlignmentProperty,TextAlignment.Center);
        missing.SetValue(TextBlock.VerticalAlignmentProperty,VerticalAlignment.Center);missing.SetValue(UIElement.VisibilityProperty,Visibility.Collapsed);
        photoCell.AppendChild(missing);
        var photoTemplate=new DataTemplate {VisualTree=photoCell};
        var noPhoto=new DataTrigger {Binding=new Binding(nameof(Row.Photo)),Value=null};
        noPhoto.Setters.Add(new Setter(UIElement.VisibilityProperty,Visibility.Visible,"NoArtwork"));photoTemplate.Triggers.Add(noPhoto);
        Table.Columns.Add(new DataGridTemplateColumn {Header="Photo",SortMemberPath="Photo",CanUserSort=true,CellTemplate=photoTemplate,Width=88});
        foreach(var column in new[]{("Calibre","Calibre",135d),("Round","Code",145d),("Pen","Pen",74d),
            ("Damage","Damage",95d),("m/s","Speed",90d),("Avg ₽ / rd","Price",110d)})
            Table.Columns.Add(new DataGridTextColumn {Header=column.Item1,Binding=new Binding(column.Item2),SortMemberPath=column.Item2,CanUserSort=true,Width=column.Item3});
        var grade=new FrameworkElementFactory(typeof(TextBlock));grade.SetBinding(TextBlock.TextProperty,new Binding(nameof(Row.Grade)));
        grade.SetBinding(TextBlock.BackgroundProperty,new Binding(nameof(Row.GradeBrush)));grade.SetValue(TextBlock.PaddingProperty,new Thickness(8,3,8,3));
        grade.SetBinding(FrameworkElement.ToolTipProperty,new Binding(nameof(Row.GradeDescription)));
        Table.Columns.Add(new DataGridTemplateColumn {Header="Tier vs class 4",SortMemberPath="Grade",CanUserSort=true,CellTemplate=new DataTemplate {VisualTree=grade},Width=new DataGridLength(1,DataGridLengthUnitType.Star),MinWidth=100});
        Table.Sorting+=(_,e)=>
        {
            e.Handled=true;
            var direction=e.Column.SortDirection==ListSortDirection.Ascending?ListSortDirection.Descending:ListSortDirection.Ascending;
            SortBy(e.Column.SortMemberPath,direction,(Keyboard.Modifiers&ModifierKeys.Shift)!=0);
        };
        layout.Children.Add(Table);
        void Refresh()
        {
            int target=ArmorClasses.SelectedItem is int selected?selected:4;
            Table.Columns.Single(c=>c.SortMemberPath=="Grade").Header=$"Tier vs class {target}";
            foreach(var row in _rows) row.UpdateGrade(library.Rating(row.Code,row.Calibre,row.Facts.Penetration,target));
            _view.Refresh();count.Text=$"{_view.Count} rounds · click a header to sort; Shift-click adds a sort · photo sorts by round name";
        }
        SearchBox.TextChanged+=(_,_)=>Refresh();ArmorClasses.SelectionChanged+=(_,_)=>Refresh();
        Table.SelectionChanged+=(_,_)=>
        {
            if(Table.SelectedItem is Row row)
            {
                detailPanel.Header=$"{row.Facts.FullName} · details & sources";
                details.Text=JsonSerializer.Serialize(new {row.Facts.ItemId,row.Facts.FullName,library.CapturedAt,row.Facts.Stats,row.Facts.Market,
                    EftAmmo=row.Facts.Eft,Kappa=row.Facts.Kappa},HybridRecognizer.JsonOptions);
            }
            else {detailPanel.Header="Round details & sources";details.Text="Select a round to see its captured stats and sources.";}
        };
        SortBy("Calibre",ListSortDirection.Ascending);SortBy("Pen",ListSortDirection.Descending,true);Refresh();
    }

    internal void SortBy(string member,ListSortDirection direction,bool additive=false)
    {
        if(!Table.Columns.Any(c=>c.SortMemberPath==member)) throw new ArgumentException("Unknown library column",nameof(member));
        if(!additive) _sorts.Clear();
        _sorts.RemoveAll(s=>s.Member==member);_sorts.Add((member,direction));
        foreach(var column in Table.Columns)
        {
            var sort=_sorts.FirstOrDefault(s=>s.Member==column.SortMemberPath);
            column.SortDirection=_sorts.Any(s=>s.Member==column.SortMemberPath)?sort.Direction:null;
        }
        _view.CustomSort=new RowComparer(_sorts.ToArray());
    }

    private sealed class RowComparer(IReadOnlyList<(string Member,ListSortDirection Direction)> sorts):IComparer
    {
        public int Compare(object? x,object? y)
        {
            if(x is not Row left || y is not Row right) return 0;
            foreach(var (member,direction) in sorts)
            {
                int value=CompareField(left,right,member,direction);
                if(value!=0) return value;
            }
            return StringComparer.Ordinal.Compare(left.Facts.ItemId,right.Facts.ItemId);
        }
    }

    internal static int CompareField(Row left,Row right,string member,ListSortDirection direction)
    {
        int sign=direction==ListSortDirection.Ascending?1:-1;
        if(member is "Calibre" or "Code" or "Photo")
            return sign*StringComparer.OrdinalIgnoreCase.Compare(member=="Calibre"?left.Calibre:left.Code,member=="Calibre"?right.Calibre:right.Code);
        double? Number(Row row)=>member switch {"Pen"=>row.PenValue,"Damage"=>row.DamageValue,"Speed"=>row.SpeedValue,"Price"=>row.PriceValue,"Grade"=>row.GradeValue,_=>null};
        var a=Number(left);var b=Number(right);
        // Missing stats remain last for both ascending and descending sorts.
        return a is null?(b is null?0:1):b is null?-1:sign*a.Value.CompareTo(b.Value);
    }
}
