using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using StashLens.Services;

namespace StashLens;

// Safe offline inspection of the exact recognition output on a saved screenshot.
// This is not a live overlay and does not access the game.
public sealed class ScreenshotPreviewWindow : Window
{
    public ScreenshotPreviewWindow(ScreenCapture capture,ScanSummary summary,string? marketDescription=null)
    {
        Title=$"{AppBranding.DisplayName} — Screenshot recognition preview";
        Width=1180; Height=830;
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        Topmost=true;
        AppTheme.Apply(this);
        var layout=new DockPanel();
        Content=layout;
        var headline=new TextBlock
        {
            Text=marketDescription??$"{summary.Scanned} slots · {summary.Keep} KEEP · {summary.Sell} SELL · {summary.Uncertain} uncertain ammo · {summary.NonAmmo} other items · {summary.Empty} empty. Green = KEEP; red = SELL when enabled.",
            Margin=new Thickness(14), FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.Wrap
        };
        DockPanel.SetDock(headline,Dock.Top);
        layout.Children.Add(headline);
        var canvas=new Canvas { Width=capture.Image.Width,Height=capture.Image.Height,ClipToBounds=true };
        canvas.Children.Add(new Image { Source=capture.AsBitmapImage(),Width=capture.Image.Width,Height=capture.Image.Height,IsHitTestVisible=false });
        // Outlines show the tiles found by automatic grid detection even when OCR
        // recognises no ammunition yet. Useful for calibration-free diagnostics.
        foreach (var tile in summary.Tiles ?? Array.Empty<System.Drawing.Rectangle>())
        {
            var result=summary.Results?.FirstOrDefault(r=>r.Bounds==tile);
            var frame=new System.Windows.Shapes.Rectangle
            {
                Width=Math.Max(1,tile.Width-2),Height=Math.Max(1,tile.Height-2),
                Stroke=new SolidColorBrush(Color.FromArgb(100,95,185,255)),
                StrokeThickness=Recognition.HighlightStyle.DiagnosticOutlineThickness,Fill=Brushes.Transparent,
                ToolTip=result is null?"Detected inventory slot (unclassified)":Recognition.RecognitionDiagnostics.Describe(result)
            };
            Canvas.SetLeft(frame,tile.X+1);Canvas.SetTop(frame,tile.Y+1);
            canvas.Children.Add(frame);
        }
        foreach(var result in (summary.Results??[]).Where(r=>r.Decision==Models.AmmoDecision.Unknown && r.PlausibleAmmo && !r.Empty))
        {
            var uncertain=new System.Windows.Shapes.Rectangle {
                Width=result.Bounds.Width-4,Height=result.Bounds.Height-4,
                Stroke=new SolidColorBrush(Color.FromRgb(255,166,40)),StrokeThickness=Recognition.HighlightStyle.OutlineThickness,
                Fill=new SolidColorBrush(Color.FromArgb(25,255,166,40)),
                ToolTip=Recognition.RecognitionDiagnostics.Describe(result)
            };
            Canvas.SetLeft(uncertain,result.Bounds.X+2);Canvas.SetTop(uncertain,result.Bounds.Y+2);canvas.Children.Add(uncertain);
        }
        foreach (var hit in summary.Hits.Where(h => marketDescription is not null || h.Decision is Models.AmmoDecision.Keep or Models.AmmoDecision.Sell))
        {
            var color=hit.Muted?Colors.Gray:hit.Decision==Models.AmmoDecision.Keep?Colors.LimeGreen:hit.Decision==Models.AmmoDecision.Sell?Colors.Tomato:Colors.Orange;
            var rect=new System.Windows.Shapes.Rectangle
            {
                Width=hit.Bounds.Width-4,Height=hit.Bounds.Height-4,
                Stroke=new SolidColorBrush(color),StrokeThickness=Recognition.HighlightStyle.OutlineThickness,
                Fill=new SolidColorBrush(Color.FromArgb(40,color.R,color.G,color.B)),
                ToolTip=$"{hit.Name} · {hit.PenInfo} · match score {hit.Confidence:F3}"
            };
            Canvas.SetLeft(rect,hit.Bounds.X+2); Canvas.SetTop(rect,hit.Bounds.Y+2);
            canvas.Children.Add(rect);
            if(hit.OverlayLabel is { } caption)
            {
                var label=new TextBlock {Text=caption,FontSize=12,Foreground=new SolidColorBrush(color),
                    Background=Brushes.Black,Padding=new Thickness(2)};
                Canvas.SetLeft(label,hit.Bounds.X+2);Canvas.SetTop(label,hit.Bounds.Bottom-20);canvas.Children.Add(label);
            }
            if(hit.ArmorRating is { } rating)
            {
                var badge=new TextBlock {Text=rating.Text,FontSize=8,Foreground=Brushes.Black,
                    Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(rating.Color)),
                    Padding=new Thickness(1),ToolTip=rating.Description};
                Canvas.SetLeft(badge,hit.Bounds.X+2);Canvas.SetTop(badge,hit.Bounds.Bottom-15);
                canvas.Children.Add(badge);
            }
        }
        // OCR diagnostics: vital when no stacks are highlighted despite detected grids.
        var debug = new TextBlock
        {
            Text="OCR samples: " + string.Join(" ; ", (summary.OcrSamples ?? Array.Empty<string>()).Take(5)),
            Foreground=Brushes.LightGray, FontSize=10, Margin=new Thickness(10,3,10,8),
            Visibility=marketDescription is null?Visibility.Visible:Visibility.Collapsed,
            TextWrapping=TextWrapping.Wrap
        };
        DockPanel.SetDock(debug,Dock.Bottom);
        layout.Children.Add(debug);
        layout.Children.Add(new Viewbox { Child=canvas, Stretch=Stretch.Uniform,Margin=new Thickness(10) });
    }
}
