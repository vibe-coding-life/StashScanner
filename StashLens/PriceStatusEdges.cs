using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using StashLens.Models;
using StashLens.Recognition;

namespace StashLens;

internal enum PriceScanState { Idle, Scanning, Waiting, Succeeded, Failed }

internal sealed class PriceStatusEdges : Grid
{
    private static readonly SolidColorBrush Blue = Colour(140, 190, 207);
    private static readonly SolidColorBrush Amber = Colour(217, 174, 99);
    private static readonly SolidColorBrush Green = Colour(142, 201, 135);
    private static readonly SolidColorBrush Red = Colour(225, 96, 90);
    private static readonly SolidColorBrush LowValue = Colour(202, 137, 124);
    private static readonly SolidColorBrush Purple = Colour(198, 155, 233);
    private static readonly SolidColorBrush Unavailable = Colour(169, 178, 173);
    private static readonly DoubleAnimation Sweep = Loop(.12, 1, 850);
    private static readonly DoubleAnimation Fade = Loop(.48, 1, 1050);
    private readonly ScaleTransform _horizontal = new();
    private readonly ScaleTransform _vertical = new();
    private readonly Border _bottom = new()
    {
        Height = 2, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false,
        RenderTransformOrigin = new Point(0, 1), Visibility = Visibility.Collapsed
    };
    private readonly Border _left = new()
    {
        Width = 2, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false,
        RenderTransformOrigin = new Point(0, 1), Visibility = Visibility.Collapsed
    };
    private ItemOverlayAnimation _motion;

    internal PriceScanState State { get; private set; }
    internal Brush StatusBrush => _bottom.Background;
    internal bool IsAnimating => _horizontal.HasAnimatedProperties || _bottom.HasAnimatedProperties;
    internal static bool IsBusy(PriceScanState state) => state is PriceScanState.Scanning or PriceScanState.Waiting;

    internal PriceStatusEdges(UIElement content)
    {
        _bottom.RenderTransform = _horizontal;
        _left.RenderTransform = _vertical;
        Children.Add(content);
        Children.Add(_bottom);
        Children.Add(_left);
        IsVisibleChanged += (_, _) => UpdateAnimation();
    }

    internal void SetMotion(ItemOverlayAnimation motion)
    {
        if (_motion == motion) return;
        _motion = motion;
        UpdateAnimation();
    }

    internal void SetState(PriceScanState state)
    {
        if (State == state) return;
        State = state;
        _bottom.Background = _left.Background = state switch
        {
            PriceScanState.Scanning => Blue,
            PriceScanState.Waiting => Amber,
            PriceScanState.Succeeded => Green,
            PriceScanState.Failed => Red,
            _ => Brushes.Transparent
        };
        _bottom.Visibility = _left.Visibility = state == PriceScanState.Idle ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, state switch
        {
            PriceScanState.Scanning => "Reading item",
            PriceScanState.Waiting => "Waiting for tooltip",
            PriceScanState.Succeeded => "Item identified",
            PriceScanState.Failed => "Item not identified",
            _ => "Item scan idle"
        });
        UpdateAnimation();
    }

    private void UpdateAnimation()
    {
        _horizontal.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _vertical.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _bottom.BeginAnimation(OpacityProperty, null);
        _left.BeginAnimation(OpacityProperty, null);
        if (!IsVisible || !IsBusy(State) || _motion == ItemOverlayAnimation.None) return;

        if (_motion == ItemOverlayAnimation.Smooth && State == PriceScanState.Scanning)
        {
            _horizontal.BeginAnimation(ScaleTransform.ScaleXProperty, Sweep);
            _vertical.BeginAnimation(ScaleTransform.ScaleYProperty, Sweep);
        }
        else
        {
            _bottom.BeginAnimation(OpacityProperty, Fade);
            _left.BeginAnimation(OpacityProperty, Fade);
        }
    }

    internal static Brush ValueBrush(ItemValueBand band) => band switch
    {
        ItemValueBand.VeryHigh => Purple,
        ItemValueBand.High => Green,
        ItemValueBand.Medium => Amber,
        ItemValueBand.Low => LowValue,
        _ => Unavailable
    };

    private static SolidColorBrush Colour(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static DoubleAnimation Loop(double from, double to, int milliseconds)
    {
        var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds))
        {
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        animation.Freeze();
        return animation;
    }
}
