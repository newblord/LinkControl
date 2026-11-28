# Writes the Markdown body of a GitHub release: what changed since the previous release
# (commit titles plus the bullet points in their messages), then install notes.
#   pwsh .github/scripts/release-notes.ps1 -Version 0.2.1 -Repo owner/name -Out notes.md
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Repo,
    [Parameter(Mandatory)] [string] $Out
)

$tag = "v$Version"
# Previous release = highest version tag other than this one.
$prev = git tag --list 'v*' --sort=-v:refname | Where-Object { $_ -ne $tag } | Select-Object -First 1
$range = if ($prev) { "$prev..HEAD" } else { 'HEAD' }

# Record separator between commits, unit separator between fields.
$raw = (git log $range --no-merges --pretty=format:'%x1e%h%x1f%s%x1f%b') -join "`n"
$changes = [System.Collections.Generic.List[string]]::new()
foreach ($entry in $raw -split [char]0x1e) {
    if (-not $entry.Trim()) { continue }
    $hash, $subject, $body = $entry -split [char]0x1f, 3
    $changes.Add("- $($subject.Trim()) ($($hash.Trim()))")

    # Body: "- " lines become sub-bullets; indented lines continue the previous bullet; trailers are dropped.
    $current = $null
    foreach ($line in "$body" -split "`n") {
        $t = $line.Trim()
        if (-not $t -or $t -match '^(Co-Authored-By|Signed-off-by):') { if ($current) { $changes.Add($current); $current = $null }; continue }
        if ($t.StartsWith('- ') -or $t.StartsWith('* ')) {
            if ($current) { $changes.Add($current) }
            $current = "  - $($t.Substring(2))"
        }
        elseif ($current) { $current += " $t" }
        else { $current = "  - $t" }
    }
    if ($current) { $changes.Add($current) }
}
if ($changes.Count -eq 0) { $changes.Add('- No code changes since the previous release (rebuild).') }

$compare = if ($prev) { "`n**Full changelog:** https://github.com/$Repo/compare/$prev...$tag`n" } else { '' }

@"
## What's changed

$($changes -join "`n")
$compare
## Install

Windows installer for LinkControl $Version (x64, self-contained, no .NET install needed).

- Download ``LinkControl-$Version-setup.exe`` and run it. Setup asks for administrator rights.
- Quit iCUE first, or tick the setup option that stops its services.
- The installer isn't code-signed yet, so Windows SmartScreen may warn you. Choose **More info**, then **Run anyway**.
- Verify the download with ``SHA256SUMS.txt``.
"@ | Set-Content -Path $Out -Encoding utf8

Get-Content $Out
