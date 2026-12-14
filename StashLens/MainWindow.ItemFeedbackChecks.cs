using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using StashLens.Models;
using StashLens.Recognition;

namespace StashLens;
public partial class MainWindow
{
    private async Task CheckItemFeedbackAsync(string directory,Action<bool,string> require)
    {
        int mode=_settings.ItemOverlayMode,detection=_settings.ItemDetectionMode;double seconds=_settings.ItemPriceSeconds;bool locked=_settings.ItemPanelLocked;
        var original=ValueQuoteContent.Content;string status=ValueStateText.Text;
        var motion=_settings.ItemOverlayMotion;ValueQuoteContent.Content=null;
        _itemCard?.Close();_itemPanel?.Close();
        try
        {
            _settings.ItemOverlayMode=2;_settings.ItemPriceSeconds=.5;_settings.ItemPanelLocked=true;_settings.ItemOverlayMotion=ItemOverlayAnimation.Smooth;
            ShowItemFeedback(new(0,0,1000,750),new(300,500),null,"Reading item…",PriceScanState.Scanning);
            await Dispatcher.Yield(DispatcherPriority.Loaded);
            var view=ValueQuoteContent.Content as PriceTextView
                ?? throw new InvalidOperationException("Item Values did not create its price view.");
            require(view.ScanState==PriceScanState.Scanning&&view.StatusEdges.IsAnimating&&_itemCard is {IsVisible:true}&&_itemPanel is {IsVisible:true},"Busy item scan has moving status edges in the app, cursor box and pinned panel");
            var cursorEdges=Descendants(_itemCard!).OfType<PriceStatusEdges>().Single();
            var pinnedEdges=Descendants(_itemPanel!).OfType<PriceStatusEdges>().Single();
            require(cursorEdges.State==PriceScanState.Scanning&&pinnedEdges.State==PriceScanState.Scanning,"All three item displays share the active scan state");
            view.StatusEdges.SetMotion(ItemOverlayAnimation.None);
            require(!view.StatusEdges.IsAnimating&&view.ScanState==PriceScanState.Scanning,"Disabling animation preserves the visible reading state");
            view.StatusEdges.SetMotion(ItemOverlayAnimation.Fade);
            require(view.StatusEdges.IsAnimating,"Subtle fade animates the active edge opacity");
            view.StatusEdges.SetMotion(ItemOverlayAnimation.Smooth);
            RenderWindow(this,directory,"item-status-reading-generated.png",380,620);
            await Task.Delay(650);
            require(_itemCard is {IsVisible:true},"A busy cursor card stays visible beyond its configured completed-result lifetime");
            ShowItemFeedback(new(0,0,1000,750),new(300,500),null,"Item not identified. Try Inspect or save scans for support.",PriceScanState.Failed);
            await Dispatcher.Yield(DispatcherPriority.Render);
            require(ReferenceEquals(ValueQuoteContent.Content,view)&&view.ScanState==PriceScanState.Failed
                &&!view.StatusEdges.IsAnimating&&view.StatusEdges.StatusBrush is SolidColorBrush red&&red.Color.R>red.Color.G*1.5,
                "Failure updates the current view, stops its animation and shows solid red edges");
            require(cursorEdges.State==PriceScanState.Failed&&cursorEdges.StatusBrush==view.StatusEdges.StatusBrush,"The reused cursor box receives the same red failure state as the app");
            RenderWindow(this,directory,"item-status-failed-generated.png",380,620);
            var failedCard = _itemCard!;
            var hidden = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            DependencyPropertyChangedEventHandler watch = (_, change) =>
            {
                if (change.NewValue is false) hidden.TrySetResult();
            };
            failedCard.IsVisibleChanged += watch;
            try
            {
                if (!failedCard.IsVisible) hidden.TrySetResult();
                var completed = await Task.WhenAny(hidden.Task, Task.Delay(TimeSpan.FromSeconds(1.5)));
                require(completed == hidden.Task && !failedCard.IsVisible, "The cursor box hides after a completed failure");
            }
            finally { failedCard.IsVisibleChanged -= watch; }
            var low=_items.Items.First(i=>ItemValueBands.Classify(i)==ItemValueBand.Low);
            ShowItemFeedback(new(0,0,1000,750),new(300,500),low,"",PriceScanState.Succeeded);
            require(ReferenceEquals(ValueQuoteContent.Content,view)&&view.ScanState==PriceScanState.Succeeded
                &&!view.StatusEdges.IsAnimating&&view.StatusEdges.StatusBrush is SolidColorBrush green&&green.Color.G>green.Color.R,
                "Successful recognition is green even when its separate price band is low value");
            ShowItemFeedback(new(0,0,1000,750),new(300,500),null,"Waiting for the full-name tooltip · retry 2/3",PriceScanState.Waiting);
            require(view.ScanState==PriceScanState.Waiting&&cursorEdges.State==PriceScanState.Waiting
                &&Descendants(_itemCard!).OfType<TextBlock>().Single(text => text.Visibility == Visibility.Visible).Text.Length==0,"Waiting clears the old cursor price and uses its own status");
            await Task.Delay(650);
            require(_itemCard is {IsVisible:true},"The waiting state stays visible through the result expiry interval");
            ClearBusyItemFeedback("Item lookup cancelled.");
            require(_itemCard is {IsVisible:false}&&view.ScanState==PriceScanState.Idle&&pinnedEdges.State==PriceScanState.Idle,"Cancellation hides the cursor box and clears both detailed views to idle");
            _settings.ItemDetectionMode=1;
            using var blank=new Services.ScreenCapture(new System.Drawing.Bitmap(1920,1080),new(0,0,1920,1080),"[GENERATED EMPTY TEST FRAME]");
            var idle=ValueQuoteContent.Content;
            await LookupItemCoreAsync(new(300,500),true,CancellationToken.None,inspectionPoll:true,clickFrame:blank);
            require(ReferenceEquals(ValueQuoteContent.Content,idle)&&_itemCard is {IsVisible:false}&&view.ScanState==PriceScanState.Idle,"Actual periodic Inspect lookup on an empty frame leaves the prior display alone instead of flashing a false red failure");
            await LookupItemCoreAsync(new(300,500),true,CancellationToken.None,clickFrame:blank);
            require(ValueQuoteContent.Content is PriceTextView {ScanState:PriceScanState.Failed}&&_itemCard is {IsVisible:true},
                "Actual explicit-click lookup on an unknown frame completes with red failure feedback in the app and overlay");
        }
        finally
        {
            _itemCard?.Close();_itemPanel?.Close();_settings.ItemOverlayMode=mode;_settings.ItemDetectionMode=detection;_settings.ItemPriceSeconds=seconds;_settings.ItemPanelLocked=locked;_settings.ItemOverlayMotion=motion;
            ValueQuoteContent.Content=original;ValueStateText.Text=status;
        }
    }
}
