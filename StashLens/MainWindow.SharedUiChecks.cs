using System.ComponentModel;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using StashLens.Services;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckSharedWindowsAsync(string directory,Action<bool,string> require)
    {
        if(_library is null) throw new InvalidDataException("UI checks require the bundled library");
        var library=new AmmoLibraryWindow(_library,4) {Owner=this};
        try
        {
            library.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            require(library.Background is ImageBrush && library.Topmost,"Library uses shared textured background and stays topmost");
            require(library.Table.Foreground.ToString()==AppTheme.Mist.ToString(),"Library table uses light text on charcoal");
            require(library.Table.Columns.All(c=>c.CanUserSort && !string.IsNullOrWhiteSpace(c.SortMemberPath)),"All eight library columns support sorting");
            require(library.VisibleRows.Count==185 && library.VisibleRows.All(r=>_library.Snapshot.Items.Single(i=>i.ItemId==r.Facts.ItemId).PenetrationApplicable),"Library excludes every nonballistic projectile");
            var firstPhoto=(BitmapSource)library.VisibleRows.First(r=>r.Facts.Code=="M855").Photo!;
            require(firstPhoto.PixelWidth==512 && firstPhoto.PixelHeight==512,"Library retains full-resolution artwork pixels");
            require(DataActions.Children.Cast<Button>().All(b=>b.ActualHeight==40 && b.Margin==new Thickness(0,0,0,8)),"Data action buttons share height and spacing");
            foreach(var column in library.Table.Columns)
            foreach(var direction in new[]{ListSortDirection.Ascending,ListSortDirection.Descending})
            {
                library.SortBy(column.SortMemberPath,direction);
                var rows=library.VisibleRows;
                require(rows.Zip(rows.Skip(1)).All(pair=>AmmoLibraryWindow.CompareField(pair.First,pair.Second,column.SortMemberPath,direction)<=0),$"Library {column.Header} orders {direction}");
            }
            // Independent numeric oracle, including values a string sort reverses.
            var template=_library.Rounds[0];
            AmmoLibraryWindow.Row Numeric(string json)=>new() {Facts=template with {Market=JsonDocument.Parse(json).RootElement.Clone()}};
            var low=Numeric("{\"avg24hPrice\":9}");var high=Numeric("{\"avg24hPrice\":100}");var absent=Numeric("{}");
            require(AmmoLibraryWindow.CompareField(low,high,"Price",ListSortDirection.Ascending)<0,"Price 9 sorts before 100 numerically");
            require(AmmoLibraryWindow.CompareField(low,high,"Price",ListSortDirection.Descending)>0,"Price 100 sorts before 9 descending");
            require(AmmoLibraryWindow.CompareField(absent,high,"Price",ListSortDirection.Ascending)>0
                && AmmoLibraryWindow.CompareField(absent,high,"Price",ListSortDirection.Descending)>0,"Missing price stays last in both directions");
            library.SortBy("Pen",ListSortDirection.Descending);
            library.SearchBox.Text="5.56";
            require(library.VisibleRows.Count>0 && library.VisibleRows.All(r=>(r.Calibre+" "+r.Facts.FullName).Contains("5.56")),"Library search filters full identities");
            require(library.Table.Columns.Single(c=>c.SortMemberPath=="Pen").SortDirection==ListSortDirection.Descending,"Filtering retains sort direction");
            library.ArmorClasses.SelectedItem=6;
            library.SortBy("Grade",ListSortDirection.Descending);
            require(library.VisibleRows.Where(r=>r.GradeValue is not null).All(r=>r.Grade=="Tier "+(r.GradeValue+1))
                && (string)library.Table.Columns.Single(c=>c.SortMemberPath=="Grade").Header=="Tier vs class 6",
                "Tier labels remain tied to selected armour class without repeated C6 prefixes");
            library.SearchBox.Text="";library.ArmorClasses.SelectedItem=4;
            // Exercise the real protected header click path. CI has no external
            // desktop automation client to initialise an automation wrapper peer.
            library.UpdateLayout();
            var penHeader=Descendants(library.Table).OfType<DataGridColumnHeader>().First(h=>h.Column?.SortMemberPath=="Pen");
            var click=typeof(DataGridColumnHeader).GetMethod("OnClick",System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic)
                ?? throw new InvalidDataException("Native column click handler missing");
            var before=penHeader.Column.SortDirection;
            click.Invoke(penHeader,null);await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            require(penHeader.Column.SortDirection!=before && penHeader.Column.SortDirection is not null,"Actual library header click sorts and updates arrow");
            library.SortBy("Pen",ListSortDirection.Descending);
            RenderWindow(library,directory,"ammo-library.png",1030,700);
        }
        finally {library.Close();}
        var preferences=new AmmoPreferencesWindow(_catalog,_settings.AmmoPreferences) {Owner=this};
        try
        {
            preferences.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            require(preferences.Background is ImageBrush && preferences.Topmost,"Ammo preferences share the main panel theme");
            var combo=Descendants((DependencyObject)preferences.Content).OfType<ComboBox>().First();
            combo.IsDropDownOpen=true;await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            require(combo.IsDropDownOpen,"Themed preference dropdown opens");
            combo.IsDropDownOpen=false;
            RenderWindow(preferences,directory,"ammo-preferences.png",650,650);
        }
        finally {preferences.Close();}
        using var image=new System.Drawing.Bitmap(256,192);
        using var capture=new ScreenCapture((System.Drawing.Bitmap)image.Clone(),new System.Drawing.Rectangle(0,0,256,192),"[UI CHECK]");
        var calibration=new CalibrationWindow(capture,64,[]) {Owner=this};
        try
        {
            calibration.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            require(calibration.Background is ImageBrush && calibration.Topmost,"Calibration controls share theme without changing screenshot pixels");
            RenderWindow(calibration,directory,"calibration.png",900,560);
        }
        finally {calibration.Close();}
        var preview=new ScreenshotPreviewWindow(capture,new ScanSummary([],0,0)) {Owner=this};
        try
        {
            preview.Show();await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            require(preview.Background is ImageBrush && preview.Topmost,"Screenshot preview shares theme without changing screenshot pixels");
            RenderWindow(preview,directory,"screenshot-preview.png",900,560);
        }
        finally {preview.Close();}
    }

    private async Task CheckScanProgressAsync(string directory,Action<bool,string> require,Action render)
    {
        BackHome_Click(this,new RoutedEventArgs());
        SetActivity("Detecting inventory grids…");
        require(ScanProgressBar.IsIndeterminate && SettingsProgressBar.IsIndeterminate,"Detection shows activity without an invented percentage");
        using var cts=new CancellationTokenSource();_running=cts;UpdateScanAction();
        using var image=new System.Drawing.Bitmap(128,64);
        var seen=new List<ScanProgress>();
        var uiProgress=TrackScan(cts);
        var observer=new InlineProgress(p=>
        {
            seen.Add(p);uiProgress.Report(p);
            if(p.Completed==1) Dispatcher.Invoke(()=>
            {
                render();
                var indicator=(FrameworkElement)ScanProgressBar.Template.FindName("PART_Indicator",ScanProgressBar);
                require(ScanProgressBar.Value==50 && indicator.ActualWidth>=ScanProgressBar.ActualWidth*.45
                    && indicator.ActualWidth<=ScanProgressBar.ActualWidth*.55,"One of two actual slots renders a half-filled progress bar");
            },DispatcherPriority.ApplicationIdle);
        });
        try
        {
            var result=await Task.Run(()=>_scanner.ScanCells(image,[new(0,0,64,64),new(64,0,64,64)],_settings,cts.Token,observer));
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            require(seen.SequenceEqual(new ScanProgress[]{new(0,2),new(1,2),new(2,2)}) && result.Scanned==2,"Real Windows scan adapter reports every processed slot monotonically");
            require(!ScanProgressBar.IsIndeterminate && ScanProgressBar.Value==100 && SettingsProgressBar.Value==100,"Both pages receive determinate completed progress");
            var delayed=TrackScan(cts);HideOverlay();delayed.Report(new(1,2));
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            require(ScanProgressBar.Visibility==Visibility.Collapsed,"Cancelled scan cannot restore a stale progress bar");
        }
        finally {_running=null;ClearActivity();UpdateScanAction();}
    }

    private sealed class InlineProgress(Action<ScanProgress> action):IProgress<ScanProgress>
    {public void Report(ScanProgress value)=>action(value);}

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(parent);i++)
        {var child=VisualTreeHelper.GetChild(parent,i);yield return child;foreach(var nested in Descendants(child)) yield return nested;}
    }

    private static void RenderWindow(Window window,string directory,string file,double width,double height)
    {
        var root=(FrameworkElement)window.Content;
        var margin=root.Margin;root.Margin=new Thickness(0);
        double contentWidth=width-margin.Left-margin.Right,contentHeight=height-margin.Top-margin.Bottom;
        root.Width=contentWidth;root.Height=contentHeight;
        root.Measure(new Size(contentWidth,contentHeight));root.Arrange(new Rect(0,0,contentWidth,contentHeight));root.UpdateLayout();root.Arrange(new Rect(0,0,contentWidth,contentHeight));
        var visual=new DrawingVisual();
        using(var context=visual.RenderOpen())
        {
            context.DrawRectangle(window.Background,null,new Rect(0,0,width,height));
            context.DrawRectangle(new VisualBrush(root) {AutoLayoutContent=false,Stretch=Stretch.Fill},null,
                new Rect(margin.Left,margin.Top,contentWidth,contentHeight));
        }
        var bitmap=new RenderTargetBitmap((int)width,(int)height,96,96,PixelFormats.Pbgra32);bitmap.Render(visual);
        var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var output=File.Create(Path.Combine(directory,file));encoder.Save(output);
    }
}
