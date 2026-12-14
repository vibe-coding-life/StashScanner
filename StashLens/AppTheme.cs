using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace StashLens;

internal static class AppTheme
{
    internal const string KappaNeededNotice = "KAPPA · STILL NEEDED";
    internal static Brush KappaAccent => Brushes.Gold;
    internal static Brush KappaItemBrush(bool needsCheck) =>
        (Brush)System.Windows.Application.Current.FindResource(needsCheck ? "KappaPossible" : "KappaNeeded");
    internal static Brush Mist => (Brush)System.Windows.Application.Current.FindResource("Mist");
    internal static Brush Muted => (Brush)System.Windows.Application.Current.FindResource("Muted");

    internal static void Apply(Window window)
    {
        window.SetResourceReference(ControlFontFamily,"CondensedFont");
        window.SetResourceReference(Window.BackgroundProperty,"WindowBackground");
        window.SetResourceReference(Window.ForegroundProperty,"Mist");
        window.FontSize=17;
        window.Icon=AppBranding.LoadWindowIcon();
        window.SourceInitialized+=(_,_)=>
        {
            AppBranding.UseDarkTitleBar(new WindowInteropHelper(window).Handle);
            var area=SystemParameters.WorkArea;
            window.Width=Math.Max(window.MinWidth,Math.Min(window.Width,area.Width-24));
            window.Height=Math.Max(window.MinHeight,Math.Min(window.Height,area.Height-24));
        };
    }

    private static DependencyProperty ControlFontFamily => System.Windows.Controls.Control.FontFamilyProperty;
}
