using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace LinkControl.Core.Diagnostics;

/// <summary>
/// Builds a pre-filled "new issue" link for the GitHub repository. Nothing is sent automatically: the link opens in
/// the browser, where the user reviews the text and submits it with their own account. Personal details (user name,
/// machine name, profile paths) are removed before the text goes into the link.
/// </summary>
public static partial class IssueReport
{
    public const string Repository = "newblord/LinkControl";

    /// <summary>GitHub rejects very long URLs; keep well under its limit.</summary>
    public const int MaxUrlLength = 7500;

    public static string BuildUrl(string title, string body, string? label = "bug")
    {
        string Url(string b) =>
            $"https://github.com/{Repository}/issues/new?title={Uri.EscapeDataString(title)}&body={Uri.EscapeDataString(b)}"
            + (label is null ? "" : $"&labels={Uri.EscapeDataString(label)}");

        var url = Url(body);
        if (url.Length <= MaxUrlLength) return url;

        // Too long: drop the oldest log lines (inside the ``` block) until it fits.
        int open = body.IndexOf("```\n", StringComparison.Ordinal);
        int close = open < 0 ? -1 : body.IndexOf("```", open + 4, StringComparison.Ordinal);
        if (open >= 0 && close > open)
        {
            var head = body[..(open + 4)];
            var tail = body[close..];
            var lines = body[(open + 4)..close].Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
            const string note = "... (earlier lines removed; attach the log file for the full history)";
            while (lines.Count > 0 && url.Length > MaxUrlLength)
            {
                lines.RemoveAt(0);
                url = Url(head + note + "\n" + string.Join("\n", lines) + "\n" + tail);
            }
        }
        return url.Length <= MaxUrlLength ? url : Url(body[..Math.Min(body.Length, 2000)] + "\n\n(report truncated)");
    }

    /// <summary>Markdown body: what happened, environment, hardware, and the recent log.</summary>
    public static string BuildBody(string summary, string version, IEnumerable<string> hardware, IEnumerable<LogEntry> log, int maxLogLines = 60)
    {
        var sb = new StringBuilder();
        sb.AppendLine("### What happened").AppendLine().AppendLine(summary).AppendLine();
        sb.AppendLine("### Steps to reproduce").AppendLine().AppendLine("<!-- What were you doing when it happened? -->").AppendLine();
        sb.AppendLine("### Environment").AppendLine();
        sb.AppendLine($"- LinkControl {version}");
        sb.AppendLine($"- {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        sb.AppendLine($"- .NET {Environment.Version}");
        foreach (var h in hardware) sb.AppendLine($"- {h}");
        sb.AppendLine().AppendLine("### Recent log").AppendLine().AppendLine("```");
        foreach (var e in log.TakeLast(maxLogLines))
        {
            sb.AppendLine(e.ToString().Split('\n')[0]);
            // Stack traces only for errors, and only their first lines.
            if (e.Level == LogLevel.Error && e.Detail is not null)
                foreach (var line in e.Detail.Split('\n').Skip(1).Take(8)) sb.AppendLine("    " + line.Trim());
        }
        sb.AppendLine("```");
        return Scrub(sb.ToString().Replace("\r\n", "\n"));
    }

    /// <summary>Remove the user name, machine name and personal folder paths.</summary>
    public static string Scrub(string text) => Scrub(text, Environment.UserName, Environment.MachineName,
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    public static string Scrub(string text, string userName, string machineName, string userProfile)
    {
        if (!string.IsNullOrEmpty(userProfile)) text = text.Replace(userProfile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        text = UsersPath().Replace(text, @"C:\Users\<user>");
        if (userName.Length >= 3) text = Regex.Replace(text, Regex.Escape(userName), "<user>", RegexOptions.IgnoreCase);
        if (machineName.Length >= 3) text = Regex.Replace(text, Regex.Escape(machineName), "<machine>", RegexOptions.IgnoreCase);
        return text;
    }

    [GeneratedRegex(@"[A-Za-z]:\\Users\\[^\\\s""']+", RegexOptions.IgnoreCase)]
    private static partial Regex UsersPath();
}
