using System.Collections.Concurrent;
using System.Text;

namespace LinkControl.Core.Diagnostics;

public enum LogLevel { Info, Warning, Error }

public sealed record LogEntry(DateTime Time, LogLevel Level, string Message, string? Detail)
{
    public override string ToString() =>
        $"{Time:yyyy-MM-dd HH:mm:ss.fff} {Level.ToString().ToUpperInvariant(),-7} {Message}" + (Detail is null ? "" : $"\n{Detail}");
}

/// <summary>
/// Process-wide log: every engine message, warning and exception (with stack trace) goes to a daily file in
/// %AppData%\LinkControl\logs (kept for 14 days) and to an in-memory buffer used for problem reports.
/// Never throws.
/// </summary>
public static class AppLog
{
    public const int KeepDays = 14;
    private const int RecentCapacity = 400;

    private static readonly Lock Gate = new();
    private static readonly ConcurrentQueue<LogEntry> Recent = new();
    private static int _errorCount;
    private static string? _dirOverride;

    public static event Action<LogEntry>? Written;

    public static string Directory => _dirOverride ?? Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LinkControl", "logs");

    public static string CurrentFile => Path.Combine(Directory, $"linkcontrol-{DateTime.Now:yyyyMMdd}.log");

    /// <summary>Errors logged since start (shown in Settings).</summary>
    public static int ErrorCount => _errorCount;

    public static IReadOnlyList<LogEntry> RecentEntries => Recent.ToArray();

    /// <summary>Tests only: write somewhere else.</summary>
    public static void UseDirectory(string dir) => _dirOverride = dir;

    public static void Info(string message) => Write(LogLevel.Info, message, null);
    public static void Warn(string message, Exception? ex = null) => Write(LogLevel.Warning, message, ex?.ToString());

    public static void Error(string message, Exception? ex = null)
    {
        var text = ex is null ? message : $"{message}: {ex.GetType().Name}: {ex.Message}";
        // A failing device can raise the same error every second; write it once a minute with a repeat count.
        lock (Repeats)
        {
            var now = DateTime.UtcNow;
            if (Repeats.TryGetValue(text, out var r) && now - r.First < RepeatWindow)
            {
                Repeats[text] = (r.First, r.Count + 1);
                return;
            }
            if (r.Count > 0) text += $" (repeated {r.Count} more times in the last minute)";
            Repeats[text.Split(" (repeated ")[0]] = (now, 0);
            if (Repeats.Count > 200) Repeats.Clear();
        }
        Interlocked.Increment(ref _errorCount);
        Write(LogLevel.Error, text, ex?.ToString());
    }

    private static readonly TimeSpan RepeatWindow = TimeSpan.FromMinutes(1);
    private static readonly Dictionary<string, (DateTime First, int Count)> Repeats = [];

    private static void Write(LogLevel level, string message, string? detail)
    {
        var entry = new LogEntry(DateTime.Now, level, message, detail);
        Recent.Enqueue(entry);
        while (Recent.Count > RecentCapacity && Recent.TryDequeue(out _)) { }
        try
        {
            lock (Gate)
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.AppendAllText(CurrentFile, entry + Environment.NewLine, Encoding.UTF8);
            }
        }
        catch { /* logging must never take the app down */ }
        try { Written?.Invoke(entry); } catch { }
    }

    /// <summary>Delete log files older than <see cref="KeepDays"/>.</summary>
    public static void Prune()
    {
        try
        {
            foreach (var f in new DirectoryInfo(Directory).EnumerateFiles("linkcontrol-*.log"))
                if (f.LastWriteTime < DateTime.Now.AddDays(-KeepDays)) f.Delete();
        }
        catch { }
    }
}
