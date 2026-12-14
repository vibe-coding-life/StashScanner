using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using StashLens.Models;
using StashLens.Services;
using StashLens.Recognition;

namespace StashLens;

internal sealed class ItemPricePanel : Window
{
    private readonly TextBlock _heading=new() {FontSize=14,Foreground=AppTheme.Muted,Margin=new Thickness(0,0,0,8)};
    private readonly PriceTextView _view;
    private bool _locked;
    private readonly Action<int,int> _moved;
    internal ItemPricePanel(bool locked,Action<int,int> moved,double backdrop=0,double textSize=14)
    {
        _locked=locked;_moved=moved;_view=new PriceTextView(null,"Click an item or open Inspect in Tarkov.",backdrop,textSize);Title=$"{AppBranding.DisplayName} — item price panel";
        Width=248;SizeToContent=SizeToContent.Height;MaxHeight=650;MinHeight=85;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;AllowsTransparency=true;
        Topmost=true;ShowInTaskbar=false;ShowActivated=false;AppTheme.Apply(this);Background=Brushes.Transparent;
        var content=new StackPanel();content.Children.Add(_heading);content.Children.Add(_view);
        var border=new Border {Background=Brushes.Transparent,Padding=new Thickness(2),Child=content};
        Content=border;
        border.MouseLeftButtonDown+=(_,e)=>
        {
            if(!_locked&&e.ClickCount==1)
            {
                DragMove();
                if(Native.TryGetWindowBounds(new WindowInteropHelper(this).Handle,out var bounds))_moved(bounds.Left,bounds.Top);
            }
        };
        SourceInitialized+=(_,_)=>SetLocked(_locked);
    }
    internal void Update(string text)=>_view.SetMessage(text);
    internal void UpdateQuote(ItemQuote item, bool kappaNeeded)=>_view.SetQuote(item, kappaNeeded);
    internal void UpdateStatus(string text,PriceScanState state)=>_view.SetMessage(text,state);
    internal void SetAppearance(double backdrop,double textSize,ItemOverlayAnimation motion)=>_view.SetAppearance(backdrop,textSize,motion);
    internal void SetValueThresholds(ItemValueThresholds thresholds)=>_view.SetValueThresholds(thresholds);
    internal void SetLocked(bool locked)
    {
        _locked=locked;_heading.Text=locked?"":"Drag to move · lock in Settings";_heading.Visibility=locked?Visibility.Collapsed:Visibility.Visible;
        nint handle=new WindowInteropHelper(this).Handle;if(handle==0)return;
        long style=Native.GetExtendedStyle(handle).ToInt64()|Native.WS_EX_TOOLWINDOW;
        if(locked)style|=Native.WS_EX_TRANSPARENT|Native.WS_EX_NOACTIVATE;
        else style&=~(Native.WS_EX_TRANSPARENT|Native.WS_EX_NOACTIVATE);
        Native.SetExtendedStyle(handle,new IntPtr(style));IsHitTestVisible=!locked;
    }
    internal void Place(int? x,int? y)
    {
        nint handle=new WindowInteropHelper(this).Handle;
        var cursor=System.Windows.Forms.Cursor.Position;
        var screen=System.Windows.Forms.Screen.FromPoint(x is int px&&y is int py?new(px,py):cursor).WorkingArea;
        Native.TryGetWindowBounds(handle,out var bounds);int width=Math.Max(100,bounds.Width),height=Math.Max(85,bounds.Height);
        int left=Math.Clamp(x??screen.Right-width-18,screen.Left,Math.Max(screen.Left,screen.Right-width));
        int top=Math.Clamp(y??screen.Top+30,screen.Top,Math.Max(screen.Top,screen.Bottom-height));
        Native.SetWindowPos(handle,Native.HWND_TOPMOST,left,top,0,0,Native.SWP_NOACTIVATE|1);
    }
}
