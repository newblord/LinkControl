using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using LinkControl.Core.Diagnostics;

namespace LinkControl.Core.Updates;

public sealed record ReleaseInfo(
    Version Version, string Tag, string Name, string Notes, string PageUrl,
    string InstallerName, string InstallerUrl, string? ChecksumsUrl);

/// <summary>
/// Looks up the latest GitHub release and downloads its installer. The only data sent is a request to the public
/// GitHub API with a "LinkControl/&lt;version&gt;" user agent. Downloads must come from GitHub over HTTPS and match the
/// SHA-256 in the release's SHA256SUMS.txt; a mismatch deletes the file.
/// </summary>
public static class UpdateService
{
    public const string LatestReleaseApi = $"https://api.github.com/repos/{IssueReport.Repository}/releases/latest";

    private static readonly Lazy<HttpClient> Http = new(() =>
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("LinkControl", CurrentVersionText));
        http.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return http;
    });

    /// <summary>Set by the app at start-up (assembly informational version without the commit suffix).</summary>
    public static string CurrentVersionText { get; set; } = "0.0.0";

    public static bool TryParseVersion(string? text, out Version version)
    {
        version = new Version(0, 0);
        if (string.IsNullOrWhiteSpace(text)) return false;
        var t = text.Trim().TrimStart('v', 'V').Split('+', '-')[0];
        return Version.TryParse(t, out version!);
    }

    public static bool IsNewer(Version candidate, Version current) => Normalize(candidate) > Normalize(current);

    private static Version Normalize(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

    /// <summary>Parse the GitHub "latest release" JSON. Null if it isn't usable (draft, no installer, bad tag).</summary>
    public static ReleaseInfo? ParseRelease(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!TryParseVersion(tag, out var version)) return null;

        string? installerName = null, installerUrl = null, sumsUrl = null;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            var name = asset.GetProperty("name").GetString() ?? "";
            var url = asset.GetProperty("browser_download_url").GetString() ?? "";
            if (name.EndsWith("-setup.exe", StringComparison.OrdinalIgnoreCase)) (installerName, installerUrl) = (name, url);
            else if (name.Equals("SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)) sumsUrl = url;
        }
        if (installerName is null || installerUrl is null || !IsTrustedUrl(installerUrl)) return null;
        if (sumsUrl is not null && !IsTrustedUrl(sumsUrl)) sumsUrl = null;

        return new ReleaseInfo(version, tag,
            root.TryGetProperty("name", out var n) ? n.GetString() ?? tag : tag,
            root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "",
            root.TryGetProperty("html_url", out var h) ? h.GetString() ?? "" : $"https://github.com/{IssueReport.Repository}/releases/tag/{tag}",
            installerName, installerUrl, sumsUrl);
    }

    /// <summary>Downloads are only accepted from GitHub over HTTPS.</summary>
    public static bool IsTrustedUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && (u.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>The SHA-256 for <paramref name="fileName"/> from a "hash  name" checksum list.</summary>
    public static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n'))
        {
            var parts = line.Trim().Split((char[])[' ', '\t', '*'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 2 && parts[1].Equals(fileName, StringComparison.OrdinalIgnoreCase) && parts[0].Length == 64)
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    public static async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        using var resp = await Http.Value.GetAsync(LatestReleaseApi, ct);
        if (resp.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // no releases yet
        resp.EnsureSuccessStatusCode();
        return ParseRelease(await resp.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Download the installer to a temp folder and verify it. Returns the file path.</summary>
    public static async Task<string> DownloadAsync(ReleaseInfo release, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (release.ChecksumsUrl is null) throw new InvalidOperationException("The release has no SHA256SUMS.txt; refusing to install an unverified download.");
        var sums = await Http.Value.GetStringAsync(release.ChecksumsUrl, ct);
        var expected = ExpectedHash(sums, release.InstallerName)
            ?? throw new InvalidOperationException($"SHA256SUMS.txt has no entry for {release.InstallerName}.");

        var dir = Path.Combine(Path.GetTempPath(), "LinkControl-update", release.Tag);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, release.InstallerName);
        var partial = path + ".part";

        using (var resp = await Http.Value.GetAsync(release.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            long? total = resp.Content.Headers.ContentLength;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(partial);
            var buf = new byte[81920];
            long done = 0;
            int n;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report((double)done / total.Value);
            }
        }

        string actual;
        await using (var f = File.OpenRead(partial)) actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
        if (actual != expected)
        {
            File.Delete(partial);
            throw new InvalidOperationException($"Downloaded installer failed verification (SHA-256 {actual}, expected {expected}).");
        }
        File.Move(partial, path, overwrite: true);
        return path;
    }
}
