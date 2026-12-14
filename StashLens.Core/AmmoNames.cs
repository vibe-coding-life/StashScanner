using System.Text.RegularExpressions;

namespace StashLens.Recognition;

/// <summary>Normalizes punctuation and explicitly documented visible short names.</summary>
public static class AmmoNames
{
    /// <summary>
    /// HydraSho is the clipped one-cell title of HydraShok in the supplied
    /// inventory screenshot. HydraShock is the user's spelling of that same
    /// name. No general prefix completion is performed: M99, AP and similar
    /// incomplete/shared labels must retain their ambiguity.
    /// </summary>
    public static string NormalizeAlias(string text)
    {
        string key = Regex.Replace(text.ToUpperInvariant(), "[^A-Z0-9]", "");
        return key is "HYDRASHO" or "HYDRASHOCK" ? "HYDRASHOK" : key;
    }
}
