using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using StashLens.Models;
using StashLens.Services;

namespace StashLens;

internal sealed class TraderResetToast:Window
{
    private readonly DispatcherTimer _expiry=new(DispatcherPriority.Normal);
    internal TraderResetToast(System.Drawing.Rectangle monitor,string trader,bool test=false,int seconds=AppSettings.DefaultTraderPopupSeconds)
    {
        Width=320;SizeToContent=SizeToContent.Height;WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        AllowsTransparency=true;ShowInTaskbar=false;ShowActivated=false;Topmost=true;IsHitTestVisible=false;
        AppTheme.Apply(this);Background=Brushes.Transparent;
        var stack=new StackPanel();stack.Children.Add(new TextBlock {Text=test?"TEST REMINDER":"TRADER RESET",FontSize=26,FontWeight=FontWeights.Bold,Foreground=new SolidColorBrush(Color.FromRgb(205,221,196))});
        stack.Children.Add(new TextBlock {Text=trader,FontSize=22,Foreground=Brushes.White,TextWrapping=TextWrapping.Wrap,Margin=new Thickness(0,4,0,0)});
        stack.Children.Add(new TextBlock {Text=test?"This is how reset reminders appear.":"Restock countdown finished.",FontSize=15,Foreground=new SolidColorBrush(Color.FromRgb(181,192,180)),Margin=new Thickness(0,6,0,0)});
        Content=new Border {Background=new SolidColorBrush(Color.FromArgb(240,23,30,25)),BorderBrush=new SolidColorBrush(Color.FromRgb(132,149,119)),BorderThickness=new Thickness(1),Padding=new Thickness(18,12,18,14),Child=stack};
        SourceInitialized+=(_,_)=>
        {
            nint handle=new WindowInteropHelper(this).Handle;
            Native.SetExtendedStyle(handle,new(Native.GetExtendedStyle(handle).ToInt64()|Native.WS_EX_LAYERED|Native.WS_EX_TRANSPARENT|Native.WS_EX_NOACTIVATE|Native.WS_EX_TOOLWINDOW));
            Native.SetWindowPos(handle,Native.HWND_TOPMOST,monitor.Left+8,monitor.Top+8,0,0,Native.SWP_NOACTIVATE|1);
        };
        void Place()
        {
            nint handle=new WindowInteropHelper(this).Handle;double factor=Native.GetDpiForWindow(handle)/96d;
            Native.SetWindowPos(handle,Native.HWND_TOPMOST,Math.Max(monitor.Left+8,monitor.Right-(int)Math.Ceiling(ActualWidth*factor)-20),monitor.Top+20,0,0,Native.SWP_NOACTIVATE|1);
        }
        // Show/SizeToContent can restore the initial native position after Loaded.
        // Place once that Show call has returned, and again after the first render.
        Loaded+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(()=>{if(IsVisible){Place();_expiry.Start();}}));
        ContentRendered+=(_,_)=>Place();
        _expiry.Interval=TimeSpan.FromSeconds(Math.Clamp(seconds,AppSettings.MinTraderPopupSeconds,AppSettings.MaxTraderPopupSeconds));
        _expiry.Tick+=(_,_)=>Close();Closed+=(_,_)=>_expiry.Stop();
    }
}
