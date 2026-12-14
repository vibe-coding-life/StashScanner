using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;
public partial class MainWindow
{
    private async Task CheckUserItemFramesAsync(string directory,Action<bool,string> require)
    {
        var reader=await ReaderAsync();
        if(!reader.IconsReady)await Task.Run(()=>reader.InitializeIcons(ItemImageData.Icons,false,CancellationToken.None));
        var cases=new[]{(File:"user-cord.png",X:1229,Y:321,Id:"59e36c6f86f774176c10a2a7"),(File:"user-broken-lcd.png",X:1070,Y:434,Id:"5d1b309586f77425227d1676"),(File:"user-ofz.png",X:809,Y:512,Id:"5d0379a886f77420407aa271"),(File:"user-ofz.png",X:868,Y:332,Id:"590a391c86f774385a33c404"),(File:"user-ofz.png",X:554,Y:606,Id:"5d6fc87386f77449db3db94e")};
        var outcomes=new List<object>();
        foreach(var test in cases)
        {
            using var image=Capture.FromFile(Path.Combine(Environment.CurrentDirectory,"tests/fixtures/item-vision",test.File));
            var cursor=new System.Drawing.Point(test.X,test.Y);
            var bounds=ItemCapture.CursorBounds(image.Bounds,image.Bounds,cursor);
            using var pixels=image.Image.Clone(bounds,System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var started=System.Diagnostics.Stopwatch.StartNew();
            var result=await Task.Run(()=>reader.Read(pixels,image.Bounds.Size,new(test.X-bounds.X,test.Y-bounds.Y),true,true,false,true,CancellationToken.None,allowInspectionFallback:false));
            outcomes.Add(new {test.File,Expected=test.Id,CaptureBounds=bounds,Milliseconds=started.ElapsedMilliseconds,Result=result});
        }
        File.WriteAllText(Path.Combine(directory,"user-item-replay.json"),JsonSerializer.Serialize(outcomes,new JsonSerializerOptions {WriteIndented=true}));
        await CheckFullTooltipPriorityAsync(directory,require);
        using var replay=JsonDocument.Parse(File.ReadAllText(Path.Combine(directory,"user-item-replay.json")));
        foreach(var row in replay.RootElement.EnumerateArray())require(row.GetProperty("Result").GetProperty("Match").GetProperty("Item").ValueKind==JsonValueKind.Object&&row.GetProperty("Result").GetProperty("Match").GetProperty("Item").GetProperty("Id").GetString()==row.GetProperty("Expected").GetString(),"Cursor crop of user click frame matches "+row.GetProperty("File").GetString());
        await CheckWishlistMasksAsync(directory,require);
        await CheckTraderPriceMaskAsync(require);
    }
    private async Task CheckTraderWatchAsync(string directory,Action<bool,string> require)
    {
        ShowHomeMode(2);UpdateLayout();
        require(TraderHomePage.IsVisible&&!ValueHomePage.IsVisible&&!HomePage.IsVisible,"Trader-watch is a separate primary page with the matching app design");
        var original=_traderRows.Select(r=>r.Timer).ToArray();var originalDeadlines=_syncedTraderDeadlines;var originalStates=_screenClockStates;
        bool popup=_settings.TraderWatchPopups,sound=_settings.TraderWatchSound,game=_settings.TraderWatchGameOnly;
        int popupSeconds=_settings.TraderPopupSeconds;double volume=_settings.TraderWatchVolume;
        try
        {
            _traderRows.Clear();TraderChoiceBox.SelectedIndex=0;TraderDurationBox.Text="01:25:00";
            StartTraderWatch_Click(this,new());
            require(_traderRows.Count==1&&_traderRows[0].Remaining.StartsWith("01:2"),"Starting a trader countdown displays its remaining time");
            TraderChoiceBox.SelectedIndex=1;TraderDurationBox.Text="00:10:00";StartTraderWatch_Click(this,new());
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            require(Descendants(TraderChoiceBox).OfType<System.Windows.Controls.TextBlock>().Any(t=>t.Text=="Therapist"),"Trader choice displays its readable name without internal record data");
            require(_traderRows.Count==2&&_settings.TraderWatches.Count==2,"Two traders can be watched independently and saved");
            TraderSoundBox.IsChecked=true;TraderPopupBox.IsChecked=false;
            require(_settings.TraderWatchSound&&!_settings.TraderWatchPopups,"Trader sound and popup options save independently");
            TraderPopupSecondsBox.Text="7";
            require(CommitTraderPopupSeconds()&&_settings.TraderPopupSeconds==7,"A valid popup duration is stored");
            TraderPopupSecondsBox.Text="31";
            require(!CommitTraderPopupSeconds()&&_settings.TraderPopupSeconds==7,"Invalid popup seconds leave the last valid duration in use");
            TraderPopupSecondsBox.Text="7";CommitTraderPopupSeconds();TraderVolumeSlider.Value=.65;
            var saved=Models.AppSettings.Load();
            require(saved.TraderPopupSeconds==7&&Math.Abs(saved.TraderWatchVolume-.65)<.001,"Popup duration and volume persist together");
            int supported=TraderWatch.Traders.Count;
            ShowTraderSyncResult(0);
            require(TraderSyncStatus.Foreground==TraderUnconfirmedBrush&&TraderSyncStatus.Text.StartsWith("No trader times confirmed"),"A sync with zero confirmations has clear red guidance");
            ShowTraderSyncResult(supported-1);
            require(TraderSyncStatus.Foreground==TraderPartialBrush&&TraderSyncStatus.Text.StartsWith($"{supported-1} of {supported}"),"A partial sync shows an amber confirmed count");
            ShowTraderSyncResult(supported);
            require(TraderSyncStatus.Foreground==TraderSyncedBrush&&TraderSyncStatus.Text==$"All {supported} traders synced.","A complete sync shows green and the supported trader count");
            TraderSoundBox.IsChecked=false;TraderGameOnlyBox.IsChecked=false;
            var due=_traderRows[0];due.Timer=due.Timer with {ResetsAt=DateTimeOffset.UtcNow.AddSeconds(-1),Notified=false};
            TraderTimer_Tick(null,EventArgs.Empty);TraderTimer_Tick(null,EventArgs.Empty);
            require(due.Timer.Notified&&_traderPending.Count==0,"An elapsed trader timer completes exactly once, including with both notifications disabled");
            StopTraderWatch_Click(new System.Windows.Controls.Button {Tag=_traderRows[1].Id},new());
            require(_traderRows.Count==1&&_settings.TraderWatches.Count==1,"Stopping a selected trader removes only that reminder and saves the change");
            var captureTime=DateTimeOffset.UtcNow;
            var cases=new[]{(Name:"Prapor",Clock:"02:24:08"),(Name:"Therapist",Clock:"00:42:26"),(Name:"Peacekeeper",Clock:"00:05:37")};
            using(var image=new System.Drawing.Bitmap(1500,900))
            {
                using(var graphics=System.Drawing.Graphics.FromImage(image))
                using(var font=new System.Drawing.Font("Segoe UI",18,System.Drawing.FontStyle.Regular,System.Drawing.GraphicsUnit.Pixel))
                {
                    graphics.Clear(System.Drawing.Color.FromArgb(22,29,25));
                    for(int i=0;i<cases.Length;i++)
                    {
                        int x=65+i*180;
                        if(i==0)graphics.FillRectangle(System.Drawing.Brushes.Khaki,x-10,80,160,140);
                        var ink=i==0?System.Drawing.Brushes.Black:System.Drawing.Brushes.White;
                        graphics.DrawString(cases[i].Name,font,ink,x,115);
                        graphics.DrawString(cases[i].Clock,font,ink,x,160);
                    }
                }
                image.Save(Path.Combine(directory,"trader-sync-generated.png"),System.Drawing.Imaging.ImageFormat.Png);
                var read=await Task.Run(()=>TraderScreenReader.Read(image,captureTime,CancellationToken.None,diagnosticPixels:true));
                File.WriteAllText(Path.Combine(directory,"trader-sync-generated.json"),JsonSerializer.Serialize(read,new JsonSerializerOptions {WriteIndented=true}));
                require(read.Timers.Count==3&&cases.All(c=>read.Timers.Any(t=>t.TraderName==c.Name&&TraderWatch.Format(t.ResetsAt-captureTime)==c.Clock)),"Native trader OCR binds generated selected/dark trader names to their exact countdowns");
                require(read.Crops is {Count:>0}&&read.Crops.All(c=>Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Convert.FromBase64String(c.PngBase64)))==c.Sha256),"Trader logs embed the exact clock crops, without a second screenshot");
                ApplyTraderScreenSync(read.Timers);TraderChoiceBox.SelectedIndex=1;TraderDurationBox.Text="";StartTraderWatch_Click(this,new());UpdateTraderSyncLabel();
                require(_traderRows.Any(r=>r.Name=="Therapist"&&r.Timer.Source=="screen")&&TraderSyncedTime.Text.StartsWith("Synced"),"Synced countdowns can start reminders without manual typing and retain their source");
            }
            // Generated layout regression, not the user's missing latest PNG.
            // Includes the symbol/rating that contaminated the uploaded clock readings.
            using(var image=new System.Drawing.Bitmap(1500,900))
            {
                using(var graphics=System.Drawing.Graphics.FromImage(image))
                using(var nameFont=new System.Drawing.Font("Segoe UI",14,System.Drawing.FontStyle.Regular,System.Drawing.GraphicsUnit.Pixel))
                using(var clockFont=new System.Drawing.Font("Segoe UI",12,System.Drawing.FontStyle.Regular,System.Drawing.GraphicsUnit.Pixel))
                {
                    graphics.Clear(System.Drawing.Color.FromArgb(22,29,25));
                    for(int i=0;i<cases.Length;i++)
                    {
                        int x=58+i*180;
                        graphics.DrawString(cases[i].Name,nameFont,System.Drawing.Brushes.White,x-12,147);
                        graphics.DrawString("4.37",clockFont,System.Drawing.Brushes.White,x,176);
                        graphics.DrawEllipse(System.Drawing.Pens.White,x-21,200,12,12);
                        graphics.DrawLine(System.Drawing.Pens.White,x-15,201,x-15,206);
                        graphics.DrawLine(System.Drawing.Pens.White,x-15,206,x-12,208);
                        graphics.DrawString(cases[i].Clock,clockFont,System.Drawing.Brushes.White,x,198);
                    }
                }
                var read=await Task.Run(()=>TraderScreenReader.Read(image,captureTime,CancellationToken.None));
                image.Save(Path.Combine(directory,"trader-sync-small-generated.png"),System.Drawing.Imaging.ImageFormat.Png);
                File.WriteAllText(Path.Combine(directory,"trader-sync-small-generated.json"),JsonSerializer.Serialize(read,new JsonSerializerOptions {WriteIndented=true}));
                require(read.Timers.Count==3&&cases.All(c=>read.Timers.Any(t=>t.TraderName==c.Name&&TraderWatch.Format(t.ResetsAt-captureTime)==c.Clock)),"Small native clocks remain readable beside restock symbols and ratings");
            }
            var nine=new[]{("Prapor","00:34:08"),("Therapist","01:12:45"),("Fence","00:00:00"),("Skier","02:00:56"),("Peacekeeper","01:34:21"),("Mechanic","00:14:53"),("Ragman","01:12:22"),("Jaeger","00:39:46"),("Ref","01:30:31")};
            using(var image=new System.Drawing.Bitmap(1920,1080))
            {
                using(var graphics=System.Drawing.Graphics.FromImage(image))
                using(var nameFont=new System.Drawing.Font("Segoe UI",14,System.Drawing.FontStyle.Regular,System.Drawing.GraphicsUnit.Pixel))
                using(var clockFont=new System.Drawing.Font("Segoe UI",12,System.Drawing.FontStyle.Regular,System.Drawing.GraphicsUnit.Pixel))
                {
                    graphics.Clear(System.Drawing.Color.FromArgb(22,29,25));
                    for(int i=0;i<nine.Length;i++)
                    {
                        int x=58+i*125;
                        if(i==0)graphics.FillRectangle(System.Drawing.Brushes.Khaki,x-48,135,120,90);
                        var ink=i==0?System.Drawing.Brushes.Black:System.Drawing.Brushes.White;
                        graphics.DrawString(nine[i].Item1,nameFont,ink,x-12,147);
                        graphics.DrawString("4.37",clockFont,System.Drawing.Brushes.White,x,176);
                        graphics.DrawEllipse(System.Drawing.Pens.White,x-21,200,12,12);
                        graphics.DrawString(nine[i].Item2,clockFont,ink,x,198);
                    }
                }
                var read=await Task.Run(()=>TraderScreenReader.Read(image,captureTime,CancellationToken.None));
                image.Save(Path.Combine(directory,"trader-sync-nine-generated.png"),System.Drawing.Imaging.ImageFormat.Png);
                File.WriteAllText(Path.Combine(directory,"trader-sync-nine-generated.json"),JsonSerializer.Serialize(read,new JsonSerializerOptions {WriteIndented=true}));
                require(read.Timers.Count==8&&nine.Where(c=>c.Item1!="Fence").All(c=>read.Timers.Any(t=>t.TraderName==c.Item1&&TraderWatch.Format(t.ResetsAt-captureTime)==c.Item2)),"Nine-column generated scene confirms every nonzero trader clock without inventing a Fence restock");
                require(read.States?.Any(s=>s.TraderName=="Fence"&&s.Confirmed&&s.Countdown==TimeSpan.Zero)==true,"Fence zero is visibly read as no active countdown");
                _screenClockStates=read.States??[];TraderChoiceBox.SelectedItem=TraderWatch.Traders.Single(t=>t.Name=="Fence");UpdateTraderSyncLabel();
                require(TraderSyncedTime.Text.Contains("00:00:00")&&TraderSyncedTime.Text.Contains("no active"),"Fence's read zero is distinguished from a failed sync in the actual controls");
            }
            RenderWindow(this,directory,"trader-watch.png",380,620);
            TraderHomePage.ScrollToBottom();UpdateLayout();RenderWindow(this,directory,"trader-watch-bottom.png",380,620);TraderHomePage.ScrollToTop();

            var tone=CreateNotificationTone();require(tone.Length==7982&&System.Text.Encoding.ASCII.GetString(tone,0,4)=="RIFF","Notification tone is a short valid PCM wave without an external asset");
            require(CreateNotificationTone(0).Skip(44).All(sample=>sample==0)&&!CreateNotificationTone(1).SequenceEqual(tone),"Volume alters the application tone samples and zero is silent");
            nint foreground=Native.GetForegroundWindow();var toast=new TraderResetToast(new(0,0,1000,750),"Therapist",true,1);
            try
            {
                var loaded=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var expired=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                toast.Loaded+=(_,_) => Dispatcher.BeginInvoke(DispatcherPriority.Loaded,new Action(() =>
                {
                    try
                    {
                        // The toast queues its final placement from its earlier Loaded handler.
                        var point=toast.PointToScreen(new Point(0,0));
                        double dpi=Native.GetDpiForWindow(new WindowInteropHelper(toast).Handle)/96d;
                        double physicalWidth=toast.ActualWidth*dpi,expectedX=1000-Math.Ceiling(physicalWidth)-20;
                        File.WriteAllText(Path.Combine(directory,"trader-popup-position.json"),JsonSerializer.Serialize(new {point.X,point.Y,toast.ActualWidth,Dpi=dpi,PhysicalWidth=physicalWidth,ExpectedX=expectedX},new JsonSerializerOptions {WriteIndented=true}));
                        require(Math.Abs(point.X-expectedX)<=2&&point.Y is >=18 and <=22,"Trader reset reminder is placed at the top-right of the target game monitor at the active Windows DPI");
                        long style=Native.GetExtendedStyle(new WindowInteropHelper(toast).Handle).ToInt64();
                        require((style&Native.WS_EX_TRANSPARENT)!=0&&(style&Native.WS_EX_NOACTIVATE)!=0&&Native.GetForegroundWindow()==foreground,"Trader popup is click-through and does not take game focus");
                        RenderWindow(toast,directory,"trader-reset-toast.png",320,140);
                        loaded.TrySetResult();
                    }
                    catch(Exception error) { loaded.TrySetException(error); }
                }));
                toast.Closed+=(_,_)=>expired.TrySetResult();
                toast.Show();
                await loaded.Task.WaitAsync(TimeSpan.FromSeconds(4));
                bool closed=await Task.WhenAny(expired.Task,Task.Delay(3500))==expired.Task;require(closed&&!toast.IsVisible,"Trader popup uses a configured one-second display period");
            }
            finally{toast.Close();}
        }
        finally
        {
            _syncedTraderDeadlines=originalDeadlines;_screenClockStates=originalStates;
            _traderRows.Clear();foreach(var timer in original)_traderRows.Add(new(timer));_traderPending.Clear();
            _settings.TraderWatchPopups=popup;_settings.TraderWatchSound=sound;_settings.TraderWatchGameOnly=game;
            TraderPopupSecondsBox.Text=popupSeconds.ToString();CommitTraderPopupSeconds();TraderVolumeSlider.Value=volume;
            TraderPopupBox.IsChecked=popup;TraderSoundBox.IsChecked=sound;TraderGameOnlyBox.IsChecked=game;SaveTraderWatches();ShowHomeMode(1);
        }
    }
}
