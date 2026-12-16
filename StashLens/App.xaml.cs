using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

namespace StashLens;

public partial class App : System.Windows.Application
{
    internal static string DataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StashLens");
    internal static string ErrorLogPath => Path.Combine(DataFolder,"last-error.txt");
    internal bool IsStartupCheck {get;private set;}
    private string? _uiEvidenceDirectory;
    private int _fatalReported;

    public App()
    {
        // Framework-only reporting still works if loading the Core DLL fails.
        DispatcherUnhandledException+=(_,args)=>
        {
            ReportFailure("Unhandled UI failure",args.Exception);
            if(IsRecoverable(args.Exception)) {args.Handled=true;Shutdown(1);}
        };
        AppDomain.CurrentDomain.UnhandledException+=(_,args)=>
        {
            if(args.ExceptionObject is Exception error)
                WriteFailure("Unhandled process failure",error);
        };
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        int uiIndex=Array.IndexOf(e.Args,"--ui-check");
        if(uiIndex>=0 && uiIndex+1<e.Args.Length) _uiEvidenceDirectory=Path.GetFullPath(e.Args[uiIndex+1]);
        IsStartupCheck=e.Args.Contains("--startup-check",StringComparer.Ordinal) || _uiEvidenceDirectory is not null;
        WriteStatus("Starting");
        try
        {
            base.OnStartup(e);
            if(!IsStartupCheck && Recognition.AppUpdates.TryRunActive(DataFolder,AppBranding.BuildVersion)) {Shutdown(0);return;}
            StartWindow();
        }
        catch(Exception error) when(IsRecoverable(error))
        {ReportFailure("Application startup",error);Shutdown(1);}
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private void StartWindow()
    {
        // Keep component type resolution inside the protected call boundary.
        var window=new MainWindow();MainWindow=window;
        window.Loaded+=(_,_)=>Dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,new Action(async ()=>
        {
            try
            {
                if(IsStartupCheck) CheckNativeDependencies();
                if(_uiEvidenceDirectory is not null) await window.RunUiChecksAsync(_uiEvidenceDirectory);
                WriteStatus(IsStartupCheck
                    ? "Startup check passed: WPF window, offline model, native image decoder and OCR loaded"
                      + $"\nCore runtime: {typeof(object).Assembly.Location}\nDesktop runtime: {typeof(Window).Assembly.Location}"
                    : "Ready");
                if(IsStartupCheck) {window.Close();Shutdown(0);}
            }
            catch(Exception error) when(IsRecoverable(error))
            {ReportFailure("Native startup check",error);Shutdown(1);}
        }));
        window.Show();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void CheckNativeDependencies()
    {
        string assets=Recognition.AssetBundle.Resolve(Path.Combine(AppContext.BaseDirectory,"Assets"),Path.Combine(DataFolder,"asset-cache"));
        string images=Path.Combine(assets,"AmmoLibrary","images");
        string photo=Directory.EnumerateFiles(images,"*-base.webp").First();
        var image=Recognition.ReferenceImageDecoder.DecodeAlpha(File.ReadAllBytes(photo));
        if(image.Width!=64 || image.Height!=64) throw new InvalidDataException("Bundled native image decoding failed");
        // Exercise Item Values as the first OCR consumer in a fresh process.
        using var itemText = new Services.ItemTextSession();
        itemText.Engine(Path.Combine(AppContext.BaseDirectory, "tessdata"));
        if(string.IsNullOrEmpty(OpenCvSharp.Cv2.GetVersionString()))throw new InvalidDataException("OpenCV initialization failed");
    }

    private void ReportFailure(string operation,Exception error)
    {
        if(Interlocked.Exchange(ref _fatalReported,1)!=0) return;
        WriteFailure(operation,error);WriteStatus("Failed: "+error.GetType().Name);
        if(IsStartupCheck) return;
        try
        {
            string message=$"{AppBranding.DisplayName} could not continue.\n\n"+error.GetBaseException().Message
                +"\n\nDetails: "+ErrorLogPath
                +"\n\nUse Start-StashScanner.cmd to collect diagnostics for a blocked publisher or DLL.";
            if(MainWindow is {IsLoaded:true} owner)
                MessageBox.Show(owner,message,$"{AppBranding.DisplayName} startup/runtime error",MessageBoxButton.OK,MessageBoxImage.Error);
            else MessageBox.Show(message,$"{AppBranding.DisplayName} startup/runtime error",MessageBoxButton.OK,MessageBoxImage.Error);
        }
        catch(Exception failure) when(IsRecoverable(failure)) { }
    }

    private static void WriteFailure(string operation,Exception error)
    {
        try
        {
            Directory.CreateDirectory(DataFolder);
            string details=error.ToString();if(details.Length>65536) details=details[..65536]+"\n[truncated]";
            string version=AppBranding.InformationalVersion;
            File.WriteAllText(ErrorLogPath,$"UTC: {DateTimeOffset.UtcNow:O}\nVersion: {version}\n"
                +$"Operation: {operation}\nRuntime: {RuntimeInformation.FrameworkDescription}\nOS: {RuntimeInformation.OSDescription}\n"
                +$"Application folder: {AppContext.BaseDirectory}\nWorking directory: {Environment.CurrentDirectory}\n\n{details}\n");
        }
        catch(Exception failure) when(IsRecoverable(failure)) { }
    }

    private static void WriteStatus(string status)
    {
        try
        {Directory.CreateDirectory(DataFolder);File.WriteAllText(Path.Combine(DataFolder,"last-startup.txt"),$"UTC: {DateTimeOffset.UtcNow:O}\n{status}\n");}
        catch(Exception failure) when(IsRecoverable(failure)) { }
    }

    private static bool IsRecoverable(Exception error)
        =>error is not (OutOfMemoryException or StackOverflowException or AccessViolationException)
            && (error is not AggregateException aggregate || aggregate.InnerExceptions.All(IsRecoverable))
            && (error.InnerException is null || IsRecoverable(error.InnerException));
}
