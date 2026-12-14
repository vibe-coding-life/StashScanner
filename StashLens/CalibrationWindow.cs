using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using StashLens.Models;
using StashLens.Services;
using Image = System.Windows.Controls.Image;
using Point = System.Windows.Point;

namespace StashLens;

// Select one or more ammo-box grid rectangles with a drag. These are stored in
// monitor-relative physical screenshot pixels and are applied during F10 scans.
public sealed class CalibrationWindow : Window
{
    private readonly ScreenCapture _capture;
    private readonly Canvas _imageCanvas;
    private readonly int _cellSize;
    private readonly List<ScanRegion> _regions;
    private Point? _start;
    private System.Windows.Shapes.Rectangle? _drag;
    public IReadOnlyList<ScanRegion> Regions => _regions;
    public bool Accepted { get; private set; }

    public CalibrationWindow(ScreenCapture capture,int cellSize,IEnumerable<ScanRegion> existing)
    {
        _capture=capture;
        _cellSize=cellSize;
        _regions=existing.Where(x=>x.MonitorDevice==capture.MonitorDevice).Select(x=>new ScanRegion
        { MonitorDevice=x.MonitorDevice,X=x.X,Y=x.Y,Width=x.Width,Height=x.Height }).ToList();
        Title=$"{AppBranding.DisplayName} — Calibrate ammo box grids";
        Width=1120;
        Height=850;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Topmost=true;
        AppTheme.Apply(this);

        var layout=new DockPanel();
        Content=layout;
        var top=new WrapPanel { Margin=new Thickness(14) };
        DockPanel.SetDock(top,Dock.Top);
        layout.Children.Add(top);
        var help=new TextBlock { Text=$"Drag from the TOP-LEFT inventory slot to the BOTTOM-RIGHT slot. Each slot = {cellSize}px. Multiple boxes supported.",VerticalAlignment=VerticalAlignment.Center,MaxWidth=800,TextWrapping=TextWrapping.Wrap };
        top.Children.Add(help);
        var save=MakeButton("Save regions",(_,_)=>{Accepted=true;DialogResult=true;Close();});
        var clear=MakeButton("Clear",(_,_)=>{_regions.Clear();Repaint();});
        top.Children.Add(clear); top.Children.Add(save);

        _imageCanvas=new Canvas { Width=capture.Image.Width,Height=capture.Image.Height,Cursor=Cursors.Cross,ClipToBounds=true };
        _imageCanvas.Children.Add(new Image { Source=capture.AsBitmapImage(),Width=capture.Image.Width,Height=capture.Image.Height,IsHitTestVisible=false });
        _imageCanvas.MouseLeftButtonDown+=StartDrag;
        _imageCanvas.MouseMove+=MoveDrag;
        _imageCanvas.MouseLeftButtonUp+=EndDrag;
        var viewbox=new Viewbox { Stretch=Stretch.Uniform,Child=_imageCanvas };
        var border=new Border { BorderBrush=Brushes.DimGray,BorderThickness=new Thickness(1),Child=viewbox,Margin=new Thickness(8) };
        layout.Children.Add(border);
        Repaint();
    }

    private System.Windows.Controls.Button MakeButton(string text,RoutedEventHandler click)
    {
        var b=new System.Windows.Controls.Button { Content=text,Padding=new Thickness(12,5,12,5),Margin=new Thickness(8,0,0,0),MinWidth=80 };
        b.Click+=click;
        return b;
    }

    private Point Clamp(Point p) => new(Math.Clamp(p.X,0,_imageCanvas.Width),Math.Clamp(p.Y,0,_imageCanvas.Height));

    private void StartDrag(object sender,MouseButtonEventArgs e)
    {
        _start=Clamp(e.GetPosition(_imageCanvas));
        _imageCanvas.CaptureMouse();
        _drag=new System.Windows.Shapes.Rectangle { Stroke=Brushes.Lime,StrokeThickness=2,Fill=new SolidColorBrush(Color.FromArgb(55,20,215,90)),IsHitTestVisible=false };
        _imageCanvas.Children.Add(_drag);
        e.Handled=true;
    }
    private void MoveDrag(object sender,System.Windows.Input.MouseEventArgs e)
    {
        if (_start is null || _drag is null) return;
        var p=Clamp(e.GetPosition(_imageCanvas));
        double x=Math.Min(p.X,_start.Value.X);
        double y=Math.Min(p.Y,_start.Value.Y);
        Canvas.SetLeft(_drag,x); Canvas.SetTop(_drag,y);
        _drag.Width=Math.Abs(p.X-_start.Value.X);
        _drag.Height=Math.Abs(p.Y-_start.Value.Y);
    }
    private void EndDrag(object sender,MouseButtonEventArgs e)
    {
        if (_start is null) return;
        var p=Clamp(e.GetPosition(_imageCanvas));
        int x=(int)Math.Round(Math.Min(_start.Value.X,p.X));
        int y=(int)Math.Round(Math.Min(_start.Value.Y,p.Y));
        int width=(int)Math.Abs(p.X-_start.Value.X);
        int height=(int)Math.Abs(p.Y-_start.Value.Y);
        int cols=(int)Math.Round((double)width/_cellSize);
        int rows=(int)Math.Round((double)height/_cellSize);
        if (cols>0 && rows>0 && x+cols*_cellSize<=_capture.Image.Width && y+rows*_cellSize<=_capture.Image.Height)
            _regions.Add(new ScanRegion { MonitorDevice=_capture.MonitorDevice,X=x,Y=y,Width=cols*_cellSize,Height=rows*_cellSize });
        _start=null;
        _imageCanvas.ReleaseMouseCapture();
        Repaint();
        e.Handled=true;
    }
    private void Repaint()
    {
        while (_imageCanvas.Children.Count>1) _imageCanvas.Children.RemoveAt(1);
        foreach (var r in _regions)
        {
            var marker=new System.Windows.Shapes.Rectangle { Width=r.Width,Height=r.Height,Stroke=Brushes.Lime,StrokeThickness=2,Fill=new SolidColorBrush(Color.FromArgb(26,28,232,110)),IsHitTestVisible=false };
            Canvas.SetLeft(marker,r.X);Canvas.SetTop(marker,r.Y);
            _imageCanvas.Children.Add(marker);
        }
    }
}
