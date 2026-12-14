using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StashLens.Services;
using StashLens.Recognition;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckPriceCaptureAsync(string directory,Action<bool,string> require)
    {
        ShowHomeMode(0);UpdateLayout();
        require(ValueHomePage.IsVisible&&!HomePage.IsVisible&&ItemModeButton.IsVisible&&AmmoModeButton.IsVisible,"Item Values and Ammo are separate primary modes");
        require(ValueDisplayBox.IsVisible&&CursorOpacitySlider.IsVisible&&PinnedOpacitySlider.IsVisible,"Overlay display and separate opacity sliders are visible on the Item Values home");
        RenderWindow(this,directory,"item-values-home.png",380,620);
        CheckValueColourSettings(directory,require);
        await CheckItemFeedbackAsync(directory,require);
        var item=_items.Items.Single(i=>i.Id=="5c0126f40db834002a125382");
        var view=new PriceTextView(item,"");
        require(view.Background is SolidColorBrush brush&&brush.Color.A==0,"Price text overlay has no opaque background by default");
        foreach(var band in new[]{ItemValueBand.Low,ItemValueBand.Medium,ItemValueBand.High,ItemValueBand.VeryHigh})
        {
            var quote=_items.Items.First(q=>ItemValueBands.Classify(q)==band);
            var strip=new PriceTextView(quote,"");
            require(Descendants(strip).OfType<TextBlock>().Any(t=>t.Text==band switch {ItemValueBand.VeryHigh=>"TOP VALUE",ItemValueBand.High=>"HIGH VALUE",ItemValueBand.Medium=>"MID VALUE",_=>"LOW VALUE"}),"Price strip visibly labels the "+band+" value band");
            var host=new Window {Content=strip,Width=240,Height=145,Background=Brushes.Black};
            try{RenderWindow(host,directory,"price-strip-"+band.ToString().ToLowerInvariant()+".png",240,145);}finally{host.Close();}
        }
        double oldCursor=CursorOpacitySlider.Value,oldPinned=PinnedOpacitySlider.Value;
        var popup=new ItemPriceOverlay {Opacity=.6};
        try
        {
            popup.ShowFeedback(new(0,0,1000,750),new(300,500),item,PriceScanState.Succeeded);
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            var content=(Canvas)popup.Content;var card=(FrameworkElement)content.Children[0];
            require(Canvas.GetLeft(card)>300&&Canvas.GetTop(card)+card.DesiredSize.Height<500,"Price text appears above and right of the cursor when it fits");
            require(Math.Abs(popup.Opacity-.6)<.01,"Cursor overlay opacity applies independently");
            _itemCard=popup;CursorOpacitySlider.Value=.65;PinnedOpacitySlider.Value=.8;
            require(Math.Abs(popup.Opacity-.65)<.001&&Math.Abs(_settings.PinnedPriceOpacity-.8)<.001,"Moving the actual sliders changes cursor opacity live and keeps pinned opacity separate");
            var saved=Models.AppSettings.Load();
            require(Math.Abs(saved.CursorPriceOpacity-.65)<.001&&Math.Abs(saved.PinnedPriceOpacity-.8)<.001,"Both opacity percentages persist for the next launch");
        }
        finally{_itemCard=null;popup.Close();CursorOpacitySlider.Value=oldCursor;PinnedOpacitySlider.Value=oldPinned;}
        var monitor = new System.Drawing.Rectangle(0, 0, 1920, 1080);
        var centre = ItemCapture.CursorBounds(monitor, monitor, new(960, 540));
        var edge = ItemCapture.CursorBounds(monitor, monitor, new(1830, 1010));
        require(centre.Size == new System.Drawing.Size(564, 302) && centre.Contains(new System.Drawing.Point(1360, 540)),
            "1080p item capture uses a 564 by 302 pixel region with room for a right-hand tooltip");
        require(ItemCapture.CursorBounds(monitor, monitor, new(1590, 540)).Contains(new System.Drawing.Point(1888, 540)),
            "The capture still covers a right-hand tooltip that fits near the window edge");
        require(edge.Size == centre.Size && monitor.Contains(edge) && edge.Contains(new System.Drawing.Point(1440, 1050)),
            "Right and bottom monitor edges keep room for a left-hand tooltip inside the same capture budget");
        var secondary = new System.Drawing.Rectangle(-3840, -200, 3840, 2160);
        var game = new System.Drawing.Rectangle(-3300, 100, 850, 460);
        var windowed = ItemCapture.CursorBounds(secondary, game, new(-2500, 500));
        require(windowed == game && ItemCapture.CursorBounds(secondary, game, new(-2440, 500)).IsEmpty,
            "Cursor capture respects a windowed game on a monitor with negative coordinates");
        require(ItemCapture.CursorBounds(secondary, secondary, new(-1800,500)).Size == new System.Drawing.Size(1128,604),
            "4K captures scale the cursor area with native game text");

        using var back=new System.Windows.Forms.Form {FormBorderStyle=System.Windows.Forms.FormBorderStyle.None,
            StartPosition=System.Windows.Forms.FormStartPosition.Manual,Bounds=new(80,80,690,400),TopMost=true,ShowInTaskbar=false,
            BackColor=System.Drawing.Color.FromArgb(20,180,50)};
        var cover=new Window {WindowStyle=WindowStyle.None,ResizeMode=ResizeMode.NoResize,Width=180,Height=180,Left=80,Top=80,Topmost=true,ShowInTaskbar=false,Background=new SolidColorBrush(Color.FromRgb(220,25,30))};
        try
        {
            back.Show();cover.Show();await Dispatcher.Yield(DispatcherPriority.Render);await Task.Delay(100);
            var point=cover.PointToScreen(new Point(80,80));bool visible=cover.IsVisible;var state=cover.WindowState;
            var cursor=new System.Drawing.Point((int)point.X,(int)point.Y);
            bool underlying=false;var captures=new List<object>();
            for(int attempt=0;attempt<8&&!underlying;attempt++)
            {
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);await Task.Delay(100);
                using var shot=ItemCapture.AroundCursor(back.Handle,cursor);
                if(shot is null)throw new InvalidDataException("The fixture cursor is outside the capture window.");
                var rgb=BitmapPixels.Read(shot.Image);
                int x=cursor.X-shot.Bounds.Left,y=cursor.Y-shot.Bounds.Top,p=(y*rgb.Width+x)*3;
                underlying=rgb.Rgb[p+1]>120&&rgb.Rgb[p]<70;
                captures.Add(new {Attempt=attempt,shot.Bounds,shot.MonitorBounds,X=x,Y=y,R=rgb.Rgb[p],G=rgb.Rgb[p+1],B=rgb.Rgb[p+2]});
                if(attempt==0)
                    require(shot.Image.Size == shot.Bounds.Size && shot.MonitorBounds.Contains(shot.Bounds)
                        && shot.Bounds.Width < shot.MonitorBounds.Width && shot.Bounds.Height < shot.MonitorBounds.Height,
                        "The native item capture returns only the cursor region with its desktop and monitor bounds");
                shot.Image.Save(Path.Combine(directory,"capture-exclusion.png"),System.Drawing.Imaging.ImageFormat.Png);
            }
            File.WriteAllText(Path.Combine(directory,"capture-exclusion.json"),JsonSerializer.Serialize(captures,new JsonSerializerOptions {WriteIndented=true}));
            require(underlying,"Actual OS capture excludes the covering window and reads the underlying pixels");
            require(cover.IsVisible==visible&&cover.WindowState==state&&cover.PointToScreen(new Point(80,80))==point,
                "Capture exclusion preserves the covering window's visibility and position");
        }
        finally{cover.Close();back.Close();}
        using var reader=new ItemVisionReader(_items.Items);
        using(var image=Capture.FromFile(System.IO.Path.Combine(Environment.CurrentDirectory,"tests/fixtures/item-vision/inspection-headset.png")))
        {
            var result=await Task.Run(()=>reader.Read(image.Image,new(1920,1080),new(400,200),true,false,true,false,CancellationToken.None));
            File.WriteAllText(System.IO.Path.Combine(directory,"native-inspection.json"),JsonSerializer.Serialize(result));
            require(result.Match.Item?.Id=="5b432b965acfc47a8774094e"&&result.Method is "Inspection title" or "Inspection name","Real headset inspection title identifies the catalogue item without image matching");
        }
        string? archive=Environment.GetEnvironmentVariable("STASHLENS_ITEM_ARCHIVE");
        require(archive is not null&&File.Exists(archive),"Full-resolution native test archive was prepared explicitly before offline UI tests");
        string data=await Task.Run(()=>ItemImageData.Install(archive!,CancellationToken.None));
        require(Directory.EnumerateFiles(data,"*.png").Count()==5408&&ItemImageData.Ready,"Production image installer preserves every canonical item PNG and ignores the non-item custom dogtag");
        await Task.Run(()=>reader.InitializeIcons(data,true,CancellationToken.None));
        require(reader.LoadedTemplates>0&&Directory.Exists(Path.Combine(App.DataFolder,"item-template-cache")),"Native image templates load successfully into the private unbranded cache");
        using(var image=Capture.FromFile(System.IO.Path.Combine(Environment.CurrentDirectory,"tests/fixtures/item-vision/medical-backpack.png")))
        {
            var result=await Task.Run(()=>reader.Read(image.Image,new(1920,1080),new(130,130),true,true,false,true,CancellationToken.None));
            File.WriteAllText(System.IO.Path.Combine(directory,"native-item-grid.json"),JsonSerializer.Serialize(result));
            require(result.Match.Item?.Id=="544fb3f34bdc2d03748b456a"&&result.Method.EndsWith("+ title"),"The captured inventory tile and native title identify Morphine");
            var iconOnly=await Task.Run(()=>reader.Read(image.Image,new(1920,1080),new(130,130),false,true,false,true,CancellationToken.None));
            require(iconOnly.Match.Item is null,"Icon-only mode abstains on the known .935 visual confusion rather than pricing the wrong injector");
        }
        ShowHomeMode(1);
    }

    private void CheckValueColourSettings(string directory, Action<bool,string> require)
    {
        var previous = _settings.ValueThresholds;
        var custom = new ItemValueThresholds(400, 2400, 8000, 65000);
        Exception? failure = null;
        try
        {
            Dispatcher.InvokeAsync(() =>
            {
                var dialog = System.Windows.Application.Current.Windows.OfType<ItemValueThresholdsWindow>().SingleOrDefault();
                if (dialog is null) return;
                try
                {
                    require(ReferenceEquals(dialog.Owner, this), "Value colours opens an owned dialog");
                    var inputs = Descendants(dialog).OfType<TextBox>().ToArray();
                    require(inputs.Length == 4, "Value colours provides a numeric input for every colour");
                    var save = Descendants(dialog).OfType<Button>().Single(b => Equals(b.Content, "Save"));
                    RenderWindow(dialog, directory, "item-value-colours.png", 320, 305);
                    inputs[0].Text = "8000";
                    inputs[1].Text = "2000";
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    require(dialog.IsVisible && dialog.Thresholds == previous, "Unordered slot cutoffs keep the dialog open");
                    inputs[0].Text = "400";
                    inputs[1].Text = "2400";
                    inputs[2].Text = "8000";
                    inputs[3].Text = "65000";
                    save.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                }
                catch (Exception error) { failure = error; }
                finally { if (dialog.IsVisible) dialog.Close(); }
            }, DispatcherPriority.ContextIdle);
            ValueColoursButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            if (failure is not null) throw new InvalidOperationException("Value colours dialog check failed", failure);
            require(_settings.ValueThresholds == custom && Models.AppSettings.Load().ValueThresholds == custom,
                "Saving value colours updates the current and next session");
            require(ValueBandLegend.Text == PriceTextView.ValueLegend(custom), "Item Values explains the saved colour thresholds");

            var quote = _items.Items.First() with { Width = 1, Height = 1, Market24h = 70000 };
            var strip = new PriceTextView(quote, "");
            var popup = new ItemPriceOverlay();
            try
            {
                strip.SetValueThresholds(custom);
                popup.SetValueThresholds(custom);
                popup.ShowFeedback(new(0,0,1000,750), new(300,500), quote, PriceScanState.Succeeded);
                var purple = PriceStatusEdges.ValueBrush(ItemValueBand.VeryHigh);
                require(strip.BorderBrush == purple && Descendants(popup).OfType<TextBlock>()
                    .Single(text => text.Visibility == Visibility.Visible).Foreground == purple,
                    "The cursor and detailed prices agree on a customised purple threshold");
            }
            finally { popup.Close(); }
        }
        finally
        {
            _settings.ValueThresholds = previous;
            RefreshValueThresholds();
            _settings.Save();
        }
    }
}
