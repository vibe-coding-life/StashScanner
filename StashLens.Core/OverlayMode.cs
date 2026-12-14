using StashLens.Models;

namespace StashLens.Recognition;

public enum OverlayMode { Off, Red, RedGreen, RedGreenOrange }
public static class OverlayModes
{
    public static OverlayMode Next(OverlayMode mode)=>mode==OverlayMode.Off?OverlayMode.RedGreenOrange:OverlayMode.Off;
    public static bool Includes(OverlayMode mode, AmmoDecision decision, bool empty = false)
        => !empty && mode != OverlayMode.Off && decision switch
        {
            AmmoDecision.Sell => true,
            AmmoDecision.Keep => mode is OverlayMode.RedGreen or OverlayMode.RedGreenOrange,
            AmmoDecision.Unknown => mode == OverlayMode.RedGreenOrange,
            _ => false
        };
    public static string Label(OverlayMode mode) => mode switch
    {
        OverlayMode.Red => "Red: SELL",
        OverlayMode.RedGreen => "Red: SELL · Green: KEEP",
        OverlayMode.RedGreenOrange => "Red: SELL · Green: KEEP · Orange: uncertain",
        _ => "Off"
    };
}
