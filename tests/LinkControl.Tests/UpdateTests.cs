using LinkControl.Core.Updates;

namespace LinkControl.Tests;

public class UpdateServiceTests
{
    private const string Release = """
        {
          "tag_name": "v0.2.4", "name": "LinkControl 0.2.4", "draft": false, "prerelease": false,
          "html_url": "https://github.com/newblord/LinkControl/releases/tag/v0.2.4",
          "body": "## What's changed\n- Something",
          "assets": [
            { "name": "LinkControl-0.2.4-setup.exe", "browser_download_url": "https://github.com/newblord/LinkControl/releases/download/v0.2.4/LinkControl-0.2.4-setup.exe" },
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://github.com/newblord/LinkControl/releases/download/v0.2.4/SHA256SUMS.txt" }
          ]
        }
        """;

    [Theory]
    [InlineData("0.2.4", "0.2.3", true)]
    [InlineData("0.10.0", "0.9.9", true)]
    [InlineData("0.2.3", "0.2.3", false)]
    [InlineData("0.2.2", "0.2.3", false)]
    [InlineData("1.0", "0.9.9", true)]
    public void Compares_versions_numerically(string candidate, string current, bool newer)
    {
        Assert.True(UpdateService.TryParseVersion(candidate, out var a));
        Assert.True(UpdateService.TryParseVersion(current, out var b));
        Assert.Equal(newer, UpdateService.IsNewer(a, b));
    }

    [Fact]
    public void Parses_tags_and_informational_versions()
    {
        Assert.True(UpdateService.TryParseVersion("v0.2.4", out var v));
        Assert.Equal(new Version(0, 2, 4), v);
        Assert.True(UpdateService.TryParseVersion("0.2.3+94a976db4cbc", out v));
        Assert.Equal(new Version(0, 2, 3), v);
        Assert.False(UpdateService.TryParseVersion("latest", out _));
    }

    [Fact]
    public void Parses_release_assets()
    {
        var r = UpdateService.ParseRelease(Release)!;
        Assert.Equal(new Version(0, 2, 4), r.Version);
        Assert.Equal("LinkControl-0.2.4-setup.exe", r.InstallerName);
        Assert.EndsWith("/SHA256SUMS.txt", r.ChecksumsUrl);
        Assert.Contains("What's changed", r.Notes);
    }

    [Fact]
    public void Rejects_drafts_prereleases_and_foreign_download_hosts()
    {
        Assert.Null(UpdateService.ParseRelease(Release.Replace("\"draft\": false", "\"draft\": true")));
        Assert.Null(UpdateService.ParseRelease(Release.Replace("\"prerelease\": false", "\"prerelease\": true")));
        Assert.Null(UpdateService.ParseRelease(Release.Replace(
            "https://github.com/newblord/LinkControl/releases/download/v0.2.4/LinkControl-0.2.4-setup.exe", "https://evil.example/setup.exe")));
        Assert.False(UpdateService.IsTrustedUrl("http://github.com/x"));                        // not HTTPS
        Assert.False(UpdateService.IsTrustedUrl("https://github.com.evil.example/x"));
        Assert.True(UpdateService.IsTrustedUrl("https://objects.githubusercontent.com/x"));
    }

    [Fact]
    public void Finds_the_installer_hash_in_the_checksum_list()
    {
        var hash = new string('a', 64);
        var sums = $"{hash}  LinkControl-0.2.4-setup.exe\r\n{new string('b', 64)}  other.exe\r\n";
        Assert.Equal(hash, UpdateService.ExpectedHash(sums, "LinkControl-0.2.4-setup.exe"));
        Assert.Null(UpdateService.ExpectedHash(sums, "missing.exe"));
    }
}
