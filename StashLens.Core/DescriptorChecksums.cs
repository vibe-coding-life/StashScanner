using System.Security.Cryptography;
using System.Text.Json;

namespace StashLens.Recognition;

/// <summary>New hashes are portable; existing Windows and Linux cache hashes remain valid.</summary>
internal static class DescriptorChecksums
{
    private static readonly JsonSerializerOptions Portable = new(HybridRecognizer.JsonOptions) { NewLine = "\n" };
    private static readonly JsonSerializerOptions LegacyWindows = new(HybridRecognizer.JsonOptions) { NewLine = "\r\n" };

    public static string Compute<T>(T value,bool windowsNewlines=false)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value,
            windowsNewlines?LegacyWindows:Portable)));
}
