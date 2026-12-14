using System.Text.Json;

namespace StashLens.Recognition;

internal static class ReferenceCacheFile
{
    internal static async Task<Exception?> TrySaveAsync<T>(string path, T document, long maximumBytes,
        JsonSerializerOptions options, CancellationToken cancellation)
    {
        try
        {
            await SaveAsync(path, document, maximumBytes, options, cancellation);
            return null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            cancellation.ThrowIfCancellationRequested();
            return error;
        }
    }

    internal static async Task SaveAsync<T>(string path, T document, long maximumBytes,
        JsonSerializerOptions options, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        string full = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        string temporary = full + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                81920, FileOptions.Asynchronous))
                await JsonSerializer.SerializeAsync(stream, document, options, cancellation);
            if (new FileInfo(temporary).Length > maximumBytes)
                throw new InvalidDataException("Ammunition reference cache exceeds the size limit.");

            // A scanner or another reader can briefly hold the old file open.
            // Retry the atomic replacement using the same complete temporary file.
            for (int retry = 0; ; retry++)
            {
                cancellation.ThrowIfCancellationRequested();
                try
                {
                    File.Move(temporary, full, overwrite: true);
                    return;
                }
                catch (Exception error) when (retry < 2 && (error is IOException or UnauthorizedAccessException))
                {
                    await Task.Delay(75 * (retry + 1), cancellation);
                }
            }
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }
}
