using System.Text.Json;
using System.Text.Json.Serialization;
using StashLens.Models;

namespace StashLens.Recognition;

[JsonConverter(typeof(AmmoPreferenceModeConverter))]
public enum AmmoPreferenceMode { Default, Whitelist, Blacklist }

public sealed record AmmoPreference(string Code, string Calibre, AmmoPreferenceMode Mode);

/// <summary>Preferences change decisions only after the recognizer has established an identity.</summary>
public static class AmmoPreferenceRules
{
    public static AmmoPreferenceMode Resolve(string code, string calibre, IEnumerable<AmmoPreference>? preferences)
    {
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(calibre) || preferences is null)
            return AmmoPreferenceMode.Default;
        string key = AmmoCatalog.Normalize(code);
        if (key.Length == 0) return AmmoPreferenceMode.Default;
        var mode = AmmoPreferenceMode.Default;
        foreach (var preference in preferences)
        {
            if (!IsValid(preference) || AmmoCatalog.Normalize(preference.Code) != key
                || !string.Equals(preference.Calibre, calibre, StringComparison.Ordinal)) continue;
            // Conflicting saved duplicates always retain the item, regardless
            // of list order. A blacklist must never defeat an explicit keep.
            if (preference.Mode == AmmoPreferenceMode.Whitelist) return AmmoPreferenceMode.Whitelist;
            if (preference.Mode == AmmoPreferenceMode.Blacklist) mode = AmmoPreferenceMode.Blacklist;
        }
        return mode;
    }

    public static List<AmmoPreference> Copy(IEnumerable<AmmoPreference>? preferences)
        => (preferences ?? []).Where(IsValid)
            .GroupBy(p => (AmmoCatalog.Normalize(p.Code), p.Calibre))
            .Select(group => (group.FirstOrDefault(p => p.Mode == AmmoPreferenceMode.Whitelist) ?? group.First()) with { })
            .ToList();

    private static bool IsValid(AmmoPreference? preference)
        => preference is not null && !string.IsNullOrWhiteSpace(preference.Code)
            && !string.IsNullOrWhiteSpace(preference.Calibre) && AmmoCatalog.Normalize(preference.Code).Length > 0
            && preference.Mode is AmmoPreferenceMode.Whitelist or AmmoPreferenceMode.Blacklist;
}

/// <summary>Malformed/unknown enum values cannot authorize an override or discard otherwise usable settings.</summary>
public sealed class AmmoPreferenceModeConverter : JsonConverter<AmmoPreferenceMode>
{
    public override AmmoPreferenceMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int number))
            return number is >= 0 and <= 2 ? (AmmoPreferenceMode)number : AmmoPreferenceMode.Default;
        if (reader.TokenType == JsonTokenType.String
            && Enum.TryParse(reader.GetString(), true, out AmmoPreferenceMode mode) && Enum.IsDefined(mode)) return mode;
        if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
            using (JsonDocument.ParseValue(ref reader)) { }
        return AmmoPreferenceMode.Default;
    }

    public override void Write(Utf8JsonWriter writer, AmmoPreferenceMode value, JsonSerializerOptions options)
        => writer.WriteStringValue(Enum.IsDefined(value) ? value.ToString() : nameof(AmmoPreferenceMode.Default));
}
