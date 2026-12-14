using System.Net.Http;
using System.Text.Json;
using System.Windows.Threading;
using StashLens.Recognition;

namespace StashLens;

public partial class MainWindow
{
    private readonly DispatcherTimer _goonTimer=new() {Interval=GoonTracking.RefreshInterval};
    private bool _refreshingGoons;
    private GoonReport? _goonReport;
    private static string GoonCacheFile=>Path.Combine(DataFolder,"goons-last-report.json");
    private string ShowGoonReport(GoonReport report,bool offline=false)
    {
        string label=GoonTracking.Label(report,DateTimeOffset.UtcNow,offline);
        const string prefix="Goons last reported: ";
        GoonStatus.Inlines.Clear();
        GoonStatus.Inlines.Add(new System.Windows.Documents.Run(prefix));
        GoonStatus.Inlines.Add(new System.Windows.Documents.Run(report.Map)
        {FontWeight=System.Windows.FontWeights.Bold,Foreground=new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(226,88,78))});
        GoonStatus.Inlines.Add(new System.Windows.Documents.Run(label[(prefix.Length+report.Map.Length)..]));
        return label;
    }
    private void ConfigureGoonTracking()
    {
        try
        {
            if(File.Exists(GoonCacheFile)&&new FileInfo(GoonCacheFile).Length<4096)
            {
                var cached=JsonSerializer.Deserialize<GoonReport>(File.ReadAllText(GoonCacheFile));
                if(cached is not null&&GoonTracking.IsValid(cached,DateTimeOffset.UtcNow))_goonReport=cached;
            }
        }
        catch(Exception error) when(FailureDiagnostics.IsRecoverable(error)) {FailureDiagnostics.TryWrite(App.ErrorLogPath,"Load Goons cache",error);}
        _goonTimer.Tick+=async (_,_)=>await RefreshGoonsAsync();
        _goonTimer.Start();_ = RefreshGoonsAsync();
    }
    private async Task RefreshGoonsAsync()
    {
        if(_refreshingGoons||_closing)return;_refreshingGoons=true;
        try
        {
            using var client=new HttpClient {Timeout=TimeSpan.FromSeconds(10),MaxResponseContentBufferSize=2*1024*1024};
            client.DefaultRequestHeaders.UserAgent.ParseAdd(AppBranding.HttpUserAgent);
            string html=await client.GetStringAsync(GoonTracking.Source,_dataLifetime.Token);
            var report=GoonTracking.Parse(html,DateTimeOffset.UtcNow)??throw new InvalidDataException("No valid Goons report returned.");
            if(_closing)return;
            _goonReport=report;
            string label=ShowGoonReport(report);
            GoonStatus.ToolTip=$"{label}\nCommunity report · {GoonTracking.Source}\nReported: {(report.ReportedAt?.ToLocalTime().ToString("g")??"time unavailable")}\nChecked: {report.CheckedAt.ToLocalTime():g} · refreshes every 5 minutes";
            Directory.CreateDirectory(DataFolder);await File.WriteAllTextAsync(GoonCacheFile,JsonSerializer.Serialize(report));
        }
        catch(Exception error) when(FailureDiagnostics.IsRecoverable(error))
        {
            if(!_closing)
            {
                string label;
                if(_goonReport is null)GoonStatus.Text=label="Goons reports unavailable";
                else label=ShowGoonReport(_goonReport,true);
                GoonStatus.ToolTip=$"{label}\nCommunity reports from {GoonTracking.Source} · retrying every 5 minutes";
            }
            if(error is not OperationCanceledException)FailureDiagnostics.TryWrite(App.ErrorLogPath,"Refresh Goons report",error);
        }
        finally {_refreshingGoons=false;}
    }
}
