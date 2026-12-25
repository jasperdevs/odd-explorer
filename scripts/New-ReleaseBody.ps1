# Writes the text of a GitHub release: the download first, then what changed.
param(
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Repository,
    [Parameter(Mandatory)] [string] $ChangelogPath,
    [Parameter(Mandatory)] [string] $OutputPath
)

$ErrorActionPreference = 'Stop'
$files = "https://github.com/$Repository/releases/download/v$Version"
# The same buttons as in the README, as they were in this version.
$pictures = "https://raw.githubusercontent.com/$Repository/v$Version/assets/readme"
$changes = (Get-Content -LiteralPath $ChangelogPath -Raw).Trim()

# The website and the app show only what is under "What's new" (ReleaseNotes.cs).
$body = @"
<p>
  <a href="$files/App-OddSearch-Setup-x64.exe"><img src="$pictures/windows.svg" alt="Windows: most PCs (x64)" height="48" /></a>
  &nbsp;
  <a href="$files/App-OddSearch-Mac-arm64.dmg"><img src="$pictures/mac.svg" alt="Mac with Apple silicon" height="48" /></a>
  &nbsp;
  <a href="$files/App-OddSearch-Linux-x64.AppImage"><img src="$pictures/linux.svg" alt="Linux: most computers (x64)" height="48" /></a>
</p>

These are for most computers. For others, see [Other downloads](#other-downloads).

Already installed? Go to **Settings** and select **About**, then **Check now**.

## What's new

$changes

Found a bug? [Report it here](https://github.com/$Repository/issues).

## Other downloads

| Your PC | Installer | Portable |
| --- | --- | --- |
| Most PCs (x64) | [Download]($files/App-OddSearch-Setup-x64.exe) | [Download]($files/App-OddSearch-Portable-x64.zip) |
| Windows on ARM | [Download]($files/App-OddSearch-Setup-arm64.exe) | [Download]($files/App-OddSearch-Portable-arm64.zip) |

| Your Mac or Linux computer | Download |
| --- | --- |
| Mac with Apple silicon | [Download]($files/App-OddSearch-Mac-arm64.dmg) |
| Mac with Intel | [Download]($files/App-OddSearch-Mac-x64.dmg) |
| Linux (x64) | [Download]($files/App-OddSearch-Linux-x64.AppImage) |
| Linux (Arm64) | [Download]($files/App-OddSearch-Linux-arm64.AppImage) |

Windows and macOS warn about OddSearch because it is not signed with a paid certificate. [How to open it](https://jasperdevs.github.io/odd-search/downloads/).
"@
Set-Content -LiteralPath $OutputPath -Value $body -Encoding utf8
