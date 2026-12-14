using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace StashLens;

internal static class AppBranding
{
    public static string DisplayName { get; } = typeof(AppBranding).Assembly
        .GetCustomAttribute<AssemblyProductAttribute>()?.Product ?? "StashScanner";
    public static string InformationalVersion { get; } = typeof(AppBranding).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
        ?? typeof(AppBranding).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public static string BuildVersion { get; } = InformationalVersion.Split('+')[0];
    public static string DisplayVersion { get; } = BuildVersion.Split('-')[0];
    public static string VersionLabel => $"v{DisplayVersion}";
    public static string WindowTitle => $"{DisplayName} {VersionLabel} Beta";
    public static string HttpUserAgent => $"{DisplayName}/{BuildVersion}";

    public static Uri WebsiteBannerUrl { get; } = new("http://stashscanner.com");
    public static Uri PatreonUrl { get; } = new("https://patreon.stashscanner.com/");
    public static Uri BuyMeACoffeeUrl { get; } = new("https://buymeacoffee.com/stashscanner");
    public static Uri DiscordInviteUrl { get; } = new("https://discord.gg/u8JdUB9hHJ");
    public static string DiscordDesktopInvite => $"discord://-/invite/{DiscordInviteUrl.AbsolutePath.Trim('/')}";
    public static string ShareInvitation =>
        $"Try {DisplayName}, a free Tarkov companion for checking item prices, comparing ammo and tracking trader restocks.\nhttps://stashscanner.com/";

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint window,int attribute,ref int value,int size);

    public static void UseDarkTitleBar(nint window)
    {
        if(System.Windows.SystemParameters.HighContrast) return;
        int enabled=1;
        // Optional native caption styling: keep Windows resizing/system controls.
        // Unsupported Windows 10 builds retain their normal system caption.
        if(DwmSetWindowAttribute(window,20,ref enabled,sizeof(int))<0)
            DwmSetWindowAttribute(window,19,ref enabled,sizeof(int));
    }

    public static ImageSource? LoadLogo() => LoadImage("app-logo.png");

    public static ImageSource? LoadWindowIcon() => LoadImage("app.ico") ?? LoadLogo();

    private static ImageSource? LoadImage(string fileName)
    {
        try
        {
            using var stream=File.OpenRead(Path.Combine(AppContext.BaseDirectory,"Assets",fileName));
            var image=new BitmapImage();
            image.BeginInit();
            image.CacheOption=BitmapCacheOption.OnLoad;
            image.StreamSource=stream;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception ex) when (IsAssetFailure(ex)) { return null; }
    }

    // The caller owns this icon; clones do not retain an asset file handle.
    public static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            using var stream=File.OpenRead(Path.Combine(AppContext.BaseDirectory,"Assets","app.ico"));
            using var icon=new System.Drawing.Icon(stream);
            return (System.Drawing.Icon)icon.Clone();
        }
        catch (Exception ex) when (IsAssetFailure(ex))
        {
            return (System.Drawing.Icon)System.Drawing.SystemIcons.Information.Clone();
        }
    }

    private static bool IsAssetFailure(Exception ex) => ex is IOException or UnauthorizedAccessException
        or ArgumentException or NotSupportedException or FormatException or ExternalException;
}
