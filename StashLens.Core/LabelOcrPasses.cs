namespace StashLens.Recognition;

/// <summary>Keep desktop and headless native OCR layouts identical.</summary>
public static class LabelOcrPasses
{
    public static string Alphabet(string pass)=>pass.StartsWith("component-digits-",StringComparison.Ordinal)?"0123456789"
        :pass.StartsWith("component-letters-",StringComparison.Ordinal)?"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz"
        :"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-. ";
    public static int PageSegmentation(string pass)
        => pass.EndsWith("-block",StringComparison.Ordinal)?6:pass.EndsWith("-word",StringComparison.Ordinal)?8
            :pass.EndsWith("-raw-line",StringComparison.Ordinal)?13:7;
}
