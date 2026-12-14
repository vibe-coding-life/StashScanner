using System.Reflection;
using System.Runtime.InteropServices;

namespace StashLens.Recognition;

/// <summary>Operation failures may recover; corrupted process state must not be hidden.</summary>
public static class FailureDiagnostics
{
    /// <summary>Leave a checkpoint even if a native dialog terminates the process.</summary>
    public static void TryWriteStage(string path,string stage)
    {
        try
        {
            string full=Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full,$"UTC: {DateTimeOffset.UtcNow:O}\nImage import stage: {stage}\n");
        }
        catch(Exception failure) when(IsRecoverable(failure)) { }
    }

    public static bool IsRecoverable(Exception error)
        => error is not (OutOfMemoryException or StackOverflowException or AccessViolationException)
            && (error is not AggregateException aggregate || aggregate.InnerExceptions.All(IsRecoverable))
            && (error.InnerException is null || IsRecoverable(error.InnerException));

    /// <summary>Best-effort local diagnostics. A failed log write cannot break recovery.</summary>
    public static void TryWrite(string path,string operation,Exception error)
    {
        try
        {
            string details=error.ToString();
            if(details.Length>65536) details=details[..65536]+"\n[truncated]";
            string version=Assembly.GetEntryAssembly()?.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? "unknown";
            string full=Path.GetFullPath(path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full,$"UTC: {DateTimeOffset.UtcNow:O}\nVersion: {version}\nOperation: {operation}\n"
                +$"Runtime: {RuntimeInformation.FrameworkDescription}\nOS: {RuntimeInformation.OSDescription}\n"
                +$"Process: {RuntimeInformation.ProcessArchitecture}\n\n{details}\n");
        }
        catch(Exception failure) when(IsRecoverable(failure)) { }
    }
}
