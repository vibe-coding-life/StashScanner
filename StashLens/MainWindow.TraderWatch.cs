using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using StashLens.Models;
using StashLens.Recognition;
using StashLens.Services;

namespace StashLens;

internal sealed class TraderWatchRow(TraderCountdown timer):INotifyPropertyChanged
{
    internal TraderCountdown Timer=timer;
    public string Id=>Timer.TraderId;
    public string Name=>Timer.TraderName;
    public string Remaining {get;private set;}="";
    public string Source=>Timer.Notified?"Countdown finished":Timer.Source=="live"?"Saved reset time":Timer.Source=="screen"?"Synced from game":"Countdown entered from game";
    public event PropertyChangedEventHandler? PropertyChanged;
    internal void Update(DateTimeOffset now)
    {Remaining=TraderWatch.Format(TraderWatch.Remaining(Timer,now));PropertyChanged?.Invoke(this,new(nameof(Remaining)));PropertyChanged?.Invoke(this,new(nameof(Source)));}
}

public partial class MainWindow
{
    private readonly ObservableCollection<TraderWatchRow> _traderRows=[];
    private readonly Queue<TraderCountdown> _traderPending=new();
    private readonly DispatcherTimer _traderTimer=new() {Interval=TimeSpan.FromSeconds(1)};
    private TraderResetToast? _traderToast;
    private System.Media.SoundPlayer? _traderSound;
    private double _traderSoundVolume;
    private void InitializeTraderWatch()
    {
        TraderChoiceBox.ItemsSource=TraderWatch.Traders;TraderChoiceBox.SelectedIndex=0;
        TraderPopupBox.IsChecked=_settings.TraderWatchPopups;TraderSoundBox.IsChecked=_settings.TraderWatchSound;TraderGameOnlyBox.IsChecked=_settings.TraderWatchGameOnly;
        TraderPopupSecondsBox.Text=_settings.TraderPopupSeconds.ToString(CultureInfo.CurrentCulture);
        TraderVolumeSlider.Value=_settings.TraderWatchVolume;
        var now=DateTimeOffset.UtcNow;
        foreach(var timer in TraderWatch.Copy(_settings.TraderWatches))
            _traderRows.Add(new(timer.ResetsAt<=now?timer with {Notified=true}:timer));
        TraderCountdownList.ItemsSource=_traderRows;_traderTimer.Tick+=TraderTimer_Tick;
        RefreshTraderRows(now);UpdateTraderSyncLabel();
    }
    private void ShowTraderHome_Click(object sender,RoutedEventArgs e)=>ShowHomeMode(2,true);
    private void ConfigureTraderTimer()
    {
        _traderTimer.Stop();
        if(System.Windows.Application.Current is App {IsStartupCheck:true})return;
        if(_traderRows.Any(r=>!r.Timer.Notified)||_traderPending.Count>0)_traderTimer.Start();
    }
    private void RefreshTraderRows(DateTimeOffset now)
    {foreach(var row in _traderRows)row.Update(now);TraderEmptyText.Visibility=_traderRows.Count==0?Visibility.Visible:Visibility.Collapsed;}
    private void SaveTraderWatches()
    {
        _settings.TraderWatches=_traderRows.Select(r=>r.Timer).ToList();
        try{_settings.Save();}catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)){TraderWatchStatus.Text="Trader-watch settings could not be saved.";}
    }
    private void StartTraderWatch_Click(object sender,RoutedEventArgs e)
    {
        if(TraderChoiceBox.SelectedItem is not TraderIdentity trader)return;
        var now=DateTimeOffset.UtcNow;DateTimeOffset reset;string source;
        if(!string.IsNullOrWhiteSpace(TraderDurationBox.Text))
        {
            if(!TraderWatch.TryDuration(TraderDurationBox.Text,out var duration)){TraderWatchStatus.Text="Enter a countdown as hh:mm:ss, for example 01:25:00.";return;}
            reset=now+duration;source="manual";
        }
        else if(_syncedTraderDeadlines.TryGetValue(trader.Id,out reset)&&reset>now)source="screen";
        else{TraderWatchStatus.Text="Open Trading in Tarkov and sync from the game, or enter its countdown.";return;}
        var existing=_traderRows.FirstOrDefault(r=>r.Id==trader.Id);if(existing is not null)_traderRows.Remove(existing);
        _traderRows.Add(new(new(trader.Id,trader.Name,reset,source)));RemovePending(trader.Id);
        SaveTraderWatches();RefreshTraderRows(now);ConfigureTraderTimer();TraderWatchStatus.Text=$"Watching {trader.Name} · resets at {reset.ToLocalTime():HH:mm:ss}.";
    }
    private void StopTraderWatch_Click(object sender,RoutedEventArgs e)
    {
        if(sender is not System.Windows.Controls.Button {Tag:string id})return;
        var row=_traderRows.FirstOrDefault(r=>r.Id==id);if(row is not null)_traderRows.Remove(row);RemovePending(id);
        SaveTraderWatches();RefreshTraderRows(DateTimeOffset.UtcNow);ConfigureTraderTimer();
    }
    private void RemovePending(string id)
    {var keep=_traderPending.Where(t=>t.TraderId!=id).ToArray();_traderPending.Clear();foreach(var timer in keep)_traderPending.Enqueue(timer);}
    private void TraderNotificationOptions_Changed(object sender,RoutedEventArgs e)
    {
        if(!_formReady)return;
        _settings.TraderWatchPopups=TraderPopupBox.IsChecked==true;_settings.TraderWatchSound=TraderSoundBox.IsChecked==true;_settings.TraderWatchGameOnly=TraderGameOnlyBox.IsChecked==true;
        SaveTraderWatches();
    }
    private void TraderVolume_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!_formReady) return;
        _settings.TraderWatchVolume = e.NewValue;
        SaveTraderWatches();
    }

    private void TraderPopupSeconds_LostKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (_formReady) CommitTraderPopupSeconds();
    }

    private void TraderPopupSeconds_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        CommitTraderPopupSeconds();
    }

    private bool CommitTraderPopupSeconds()
    {
        if (!int.TryParse(TraderPopupSecondsBox.Text, out int seconds)
            || seconds is < AppSettings.MinTraderPopupSeconds or > AppSettings.MaxTraderPopupSeconds)
        {
            TraderPopupError.Text = $"Enter a whole number from {AppSettings.MinTraderPopupSeconds} to {AppSettings.MaxTraderPopupSeconds} seconds.";
            TraderPopupError.Visibility = Visibility.Visible;
            return false;
        }

        TraderPopupError.Visibility = Visibility.Collapsed;
        if (_settings.TraderPopupSeconds != seconds)
        {
            _settings.TraderPopupSeconds = seconds;
            SaveTraderWatches();
        }
        return true;
    }

    private void TraderTimer_Tick(object? sender,EventArgs e)
    {
        var now=DateTimeOffset.UtcNow;bool changed=false;
        foreach(var row in _traderRows)
            if(TraderWatch.IsDue(row.Timer,now)){row.Timer=row.Timer with {Notified=true};_traderPending.Enqueue(row.Timer);changed=true;}
        RefreshTraderRows(now);UpdateTraderSyncLabel();if(changed)SaveTraderWatches();
        bool allowed=!_settings.TraderWatchGameOnly||ItemClickListener.IsTarkovWindow(Native.GetForegroundWindow());
        if(allowed&&_traderPending.Count>0&&_traderToast is null)
        {
            var timer=_traderPending.Dequeue();TraderWatchStatus.Text=$"{timer.TraderName} restock countdown finished.";
            ShowTraderAlert(timer.TraderName,false);
        }
        if(!_traderRows.Any(r=>!r.Timer.Notified)&&_traderPending.Count==0)_traderTimer.Stop();
    }
    private void TestTraderAlert_Click(object sender, RoutedEventArgs e)
    {
        if (_settings.TraderWatchPopups && !CommitTraderPopupSeconds())
        {
            TraderPopupSecondsBox.Focus();
            return;
        }
        string name = (TraderChoiceBox.SelectedItem as TraderIdentity)?.Name ?? "Trader";
        TraderWatchStatus.Text = _settings.TraderWatchPopups || _settings.TraderWatchSound
            ? "Test reminder played using your notification settings."
            : "Popup and sound are both disabled. Countdown timers still work.";
        ShowTraderAlert(name, true);
    }

    private void ShowTraderAlert(string trader, bool test)
    {
        if (_settings.TraderWatchPopups)
        {
            _traderToast?.Close();
            var toast = new TraderResetToast(TraderMonitor(), trader, test, _settings.TraderPopupSeconds);
            _traderToast = toast;
            toast.Closed += (_, _) => { if (ReferenceEquals(_traderToast, toast)) _traderToast = null; };
            toast.Show();
        }
        if (!_settings.TraderWatchSound || _settings.TraderWatchVolume == 0) return;

        try
        {
            double volume = _settings.TraderWatchVolume;
            if (_traderSound is null || _traderSoundVolume != volume)
            {
                _traderSound?.Stop();
                _traderSound?.Dispose();
                _traderSound = new System.Media.SoundPlayer(new MemoryStream(CreateNotificationTone(volume)));
                _traderSoundVolume = volume;
            }
            _traderSound.Play();
        }
        catch (Exception error) when (FailureDiagnostics.IsRecoverable(error))
        {
            TraderWatchStatus.Text = "The reminder sound could not play.";
        }
    }

    private static System.Drawing.Rectangle TraderMonitor()
    {
        foreach(var process in Process.GetProcessesByName("EscapeFromTarkov"))
            using(process)try{if(process.MainWindowHandle!=0)return System.Windows.Forms.Screen.FromHandle(process.MainWindowHandle).Bounds;}
            catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)){}
        return System.Windows.Forms.Screen.FromHandle(Native.GetForegroundWindow()).Bounds;
    }
    internal static byte[] CreateNotificationTone(double volume = AppSettings.DefaultTraderVolume, double frequency = 880)
    {
        const int rate=22050,count=3969;using var memory=new MemoryStream();using var writer=new BinaryWriter(memory,Encoding.ASCII,true);
        writer.Write(Encoding.ASCII.GetBytes("RIFF"));writer.Write(36+count*2);writer.Write(Encoding.ASCII.GetBytes("WAVEfmt "));writer.Write(16);writer.Write((short)1);writer.Write((short)1);writer.Write(rate);writer.Write(rate*2);writer.Write((short)2);writer.Write((short)16);writer.Write(Encoding.ASCII.GetBytes("data"));writer.Write(count*2);
        double amplitude = 4000 * Math.Clamp(volume, 0, 1);
        for (int i = 0; i < count; i++)
        {
            double fade = Math.Pow(Math.Sin(Math.PI * i / (count - 1)), 2);
            writer.Write((short)(amplitude * fade * Math.Sin(2 * Math.PI * frequency * i / rate)));
        }
        writer.Flush();return memory.ToArray();
    }
}
