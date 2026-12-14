using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using StashLens.Models;
using StashLens.Services;
using StashLens.Recognition;

namespace StashLens;

public partial class MainWindow
{
    private async Task CheckClickPricesAsync(string directory,Action<bool,string> require)
    {
        require(new AppSettings().ItemPriceSeconds==2&&new AppSettings().AutoItemLookup&&new AppSettings().ItemClickRequiresShift,"Fresh settings default to modifier-click lookup and a two-second cursor card");
        require(_itemClicks is null,"Startup/UI verification installs no global click listener");
        using(var passive=new ItemClickListener(Dispatcher,(_,_,_)=>{}))
            require(passive.Installed,"Actual Windows passive mouse hook installs and disposes without sending input");
        require(!ItemClickListener.IsTarkovWindow(new WindowInteropHelper(this).Handle),"Click detection excludes StashScanner windows");
        var snapshot=_settings.Snapshot();
        require(snapshot.AutoItemLookup==_settings.AutoItemLookup&&snapshot.ItemPriceSeconds==_settings.ItemPriceSeconds&&snapshot.ItemOverlayMode==_settings.ItemOverlayMode&&snapshot.ItemOverlayMotion==_settings.ItemOverlayMotion,"Scan/settings snapshots retain item overlay preferences");
        var panel=new ItemPricePanel(false,(_,_)=>{}){Owner=this};
        try
        {
            panel.Show();panel.Update("Corrugated hose\n24h flea: 79,269 ₽ · Best trader: 4,856 ₽ · Therapist\nDated estimate · base item only");
            panel.Place(null,null);panel.UpdateLayout();
            require(panel.Topmost&&panel.IsHitTestVisible,"Movable price panel is topmost and accepts dragging while unlocked");
            panel.SetLocked(true);
            long style=Native.GetExtendedStyle(new WindowInteropHelper(panel).Handle).ToInt64();
            require(!panel.IsHitTestVisible&&(style&Native.WS_EX_TRANSPARENT)!=0&&(style&Native.WS_EX_NOACTIVATE)!=0,"Locked panel enables native click-through and nonactivation");
            panel.SetLocked(false);require(panel.IsHitTestVisible,"Panel can be unlocked again through settings");
            RenderWindow(panel,directory,"item-pinned-panel.png",390,240);
        }
        finally{panel.Close();}
        var timed=new ItemPriceOverlay();
        try
        {
            var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            timed.IsVisibleChanged += (_, change) =>
            {
                if (change.NewValue is false) hidden.TrySetResult();
            };
            timed.SetAppearance(.5,14,ItemOverlayAnimation.Smooth);
            timed.ShowFeedback(new(0,0,1000,700),new(200,500),_items.Items.First(),PriceScanState.Succeeded);
            require(timed.IsVisible && timed.ScanState == PriceScanState.Succeeded,
                "The timed cursor box shows the result before expiring");
            var completed = await Task.WhenAny(hidden.Task, Task.Delay(TimeSpan.FromSeconds(1.5)));
            require(completed == hidden.Task && !timed.IsVisible && timed.ScanState == PriceScanState.Idle,
                "Cursor box hides at the configured expiry and clears its state");
        }
        finally{timed.Close();}
    }
}
