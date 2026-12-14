using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using StashLens.Services;
using Point = System.Windows.Point;
using Rectangle = System.Drawing.Rectangle;

namespace StashLens;

public sealed class OverlayWindow : Window
{
    private readonly Canvas _canvas=new() { Background=Brushes.Transparent,IsHitTestVisible=false };
    private readonly Rectangle _physicalBounds;

    public OverlayWindow(Rectangle bounds,List<AmmoHit> hits)
    {
        _physicalBounds=bounds;
        WindowStyle=WindowStyle.None;
        AllowsTransparency=true;
        Background=Brushes.Transparent;
        ShowInTaskbar=false;
        ShowActivated=false;
        Topmost=true;
        ResizeMode=ResizeMode.NoResize;
        Content=_canvas;
        IsHitTestVisible=false;
        Loaded += (_,_) => Draw(hits);
        SourceInitialized += OverlaySourceInitialized;
    }

    private void OverlaySourceInitialized(object? sender,EventArgs args)
    {
        var handle=new WindowInteropHelper(this).Handle;
        var style=Native.GetExtendedStyle(handle).ToInt64();
        Native.SetExtendedStyle(handle,new IntPtr(style | Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW));
        HwndSource.FromHwnd(handle)?.AddHook((nint hwnd,int msg,nint wp,nint lp,ref bool handled) =>
        {
            if (msg==Native.WM_NCHITTEST) { handled=true; return new IntPtr(Native.HTTRANSPARENT); }
            return IntPtr.Zero;
        });
        Native.SetWindowPos(handle,Native.HWND_TOPMOST,_physicalBounds.X,_physicalBounds.Y,_physicalBounds.Width,_physicalBounds.Height,Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
        // The native window uses physical pixels; WPF layout uses device independent
        // pixels. Set the actual transparent drawing surface dimensions after the
        // window has been moved to its target monitor and assigned that monitor DPI.
        uint dpi=Native.GetDpiForWindow(handle);
        double dip=96.0/(dpi==0 ? 96 : dpi);
        Width=_physicalBounds.Width*dip;
        Height=_physicalBounds.Height*dip;
        _canvas.Width=Width;
        _canvas.Height=Height;
        Native.SetWindowPos(handle,Native.HWND_TOPMOST,_physicalBounds.X,_physicalBounds.Y,_physicalBounds.Width,_physicalBounds.Height,Native.SWP_NOACTIVATE | Native.SWP_SHOWWINDOW);
    }

    private void Draw(List<AmmoHit> hits)
    {
        // WPF uses device-independent pixels; screenshot and item rectangles are physical pixels.
        var source=PresentationSource.FromVisual(this);
        double pxToDipX=source?.CompositionTarget?.TransformFromDevice.M11 ?? 1;
        double pxToDipY=source?.CompositionTarget?.TransformFromDevice.M22 ?? 1;
        foreach (var hit in hits)
        {
            var layout = Recognition.OverlayGeometry.ToDip(hit.Bounds, 1 / pxToDipX, 1 / pxToDipY);
            bool keep=hit.Decision==Models.AmmoDecision.Keep;
            var color=hit.Muted ? Color.FromRgb(153,157,156) : hit.Decision == Models.AmmoDecision.Unknown ? Color.FromRgb(255,166,40)
                : keep ? Color.FromRgb(40,238,115) : Color.FromRgb(245,62,68);
            var rect=new System.Windows.Shapes.Rectangle
            {
                Width=layout.Width,
                Height=layout.Height,
                Stroke=new SolidColorBrush(color),
                StrokeThickness=Recognition.HighlightStyle.OutlineThickness,
                Fill=new SolidColorBrush(Color.FromArgb(30,color.R,color.G,color.B)),
                IsHitTestVisible=false,
                ToolTip=null
            };
            Canvas.SetLeft(rect,layout.Left);
            Canvas.SetTop(rect,layout.Top);
            _canvas.Children.Add(rect);
            if(hit.OverlayLabel is { } caption)
            {
                var label=new TextBlock {Text=caption,FontSize=12,FontWeight=FontWeights.SemiBold,
                    Foreground=new SolidColorBrush(color),Background=new SolidColorBrush(Color.FromArgb(225,15,20,16)),
                    Padding=new Thickness(3,1,3,1),MaxWidth=Math.Max(1,layout.Width-4),
                    TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false};
                Canvas.SetLeft(label,layout.Left+2);Canvas.SetTop(label,layout.Top+Math.Max(0,layout.Height-20));
                _canvas.Children.Add(label);
            }
            if(hit.ArmorRating is { } rating && hit.Decision!=Models.AmmoDecision.Unknown)
            {
                var grade=new TextBlock {
                    Text=rating.Text,FontSize=8,FontWeight=FontWeights.SemiBold,Foreground=Brushes.Black,
                    Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(rating.Color)),
                    Padding=new Thickness(1),MaxWidth=Math.Max(1,layout.Width-2),
                    TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false
                };
                Canvas.SetLeft(grade,layout.Left+1);
                Canvas.SetTop(grade,layout.Top+Math.Max(0,layout.Height-(hit.PriceLabel is null?13:25)));
                _canvas.Children.Add(grade);
            }
            if (hit.PriceLabel is not null && hit.Decision != Models.AmmoDecision.Unknown)
            {
                var price = new TextBlock
                {
                    Text = hit.PriceLabel, FontSize = 8, Foreground = Brushes.White,
                    Background = new SolidColorBrush(Color.FromArgb(190, 15, 20, 16)),
                    MaxWidth = Math.Max(1, layout.Width - 2), TextTrimming = TextTrimming.CharacterEllipsis,
                    IsHitTestVisible = false, Padding = new Thickness(1)
                };
                Canvas.SetLeft(price, layout.Left + 1);
                Canvas.SetTop(price, layout.Top + Math.Max(0, layout.Height - 13));
                _canvas.Children.Add(price);
            }
        }
    }
}
