# Builds OddExplorer for Windows and makes what people download, and the files automatic updates use.
#
#   scripts/pack.ps1 win-x64|win-arm64 [folder for the result]
#
# Needs the .NET SDK, Rust (for win-arm64 on an x64 machine also "rustup target add aarch64-pc-windows-msvc") and
# "dotnet tool install -g vpk --version 0.0.1298". A package of the last release in that folder
# makes the update from it a small one.
param(
    [Parameter(Mandatory)] [ValidateSet('win-x64', 'win-arm64')] [string] $Rid,
    [string] $Out = "artifacts/$Rid"
)

$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
$env:PATH += ";$env:USERPROFILE\.dotnet\tools"
$version = ([xml](Get-Content Directory.Build.props -Raw)).SelectSingleNode('//Version').InnerText.Trim()
$processor = $Rid -replace '^win-', ''
$publish = "artifacts/build-$Rid"
if (Test-Path $publish) { Remove-Item $publish -Recurse -Force }
$Out = (New-Item -ItemType Directory -Path $Out -Force).FullName

# The app, and the command in a folder of its own: Windows takes oddexplorer.exe and OddExplorer.exe for the same file, and
# only this folder goes on the path.
foreach ($part in @('src/OddExplorer', $publish), @('src/OddExplorer.Cli', "$publish/command")) {
    dotnet publish $part[0] -c Release -r $Rid --no-self-contained -p:PublishSingleFile=true -o $part[1]
    if ($LASTEXITCODE -ne 0) { throw "$($part[0]) was not built ($LASTEXITCODE)." }
}
if (-not (Test-Path "$publish/command/oddexplorer.exe")) { throw 'The command is not in the package.' }
# The Rust side of the search. Without it they would still work, the other way in C#, and nobody would notice.
foreach ($folder in $publish, "$publish/command") {
    if (-not (Test-Path "$folder/odd_engine.dll")) { throw "The library of the search is not in $folder." }
}

$packArgs = @(
  'pack',
  '--packId', 'JasperDevs.OddExplorer',
  '--packVersion', $version,
  '--packDir', $publish,
  '--mainExe', 'OddExplorer.exe',
  '--packTitle', 'OddExplorer',
  '--packAuthors', 'jasperdevs',
  '--icon', 'src/OddExplorer/Assets/oddexplorer.ico',
  '--channel', $Rid,
  '--runtime', $Rid,
  '--releaseNotes', 'CHANGELOG.md',
  # What setup and updates install when it is missing.
  '--framework', "net10.0-$processor-desktop"
)
$packArgs += @('--outputDir', $Out)
# With a certificate one day: $packArgs += @('--signParams', '/fd SHA256 /sha1 <thumbprint> /tr https://timestamp.digicert.com /td SHA256')
& vpk @packArgs
if ($LASTEXITCODE -ne 0) { throw "Velopack failed ($LASTEXITCODE)." }

# The last release was only needed to compare with. It is not part of this one.
Get-ChildItem $Out -Filter '*-full.nupkg' | Where-Object Name -notlike "*-$version-*" | Remove-Item
$required = @(
  '*-Setup.exe',
  '*-Portable.zip',
  '*-full.nupkg',
  'RELEASES-*',
  'releases.*.json',
  'assets.*.json'
)
foreach ($pattern in $required) {
  if (-not (Get-ChildItem $Out -Filter $pattern | Select-Object -First 1)) {
    throw "Expected Velopack output '$pattern' was not found in $Out."
  }
}

# These names stay the same: links to the newest installer or portable copy use them.
# Installed copies of OddExplorer link to the installer by this name (UpdateService.GetInstallerName).
$setupName = "App-OddExplorer-Setup-$processor.exe"
$portableName = "App-OddExplorer-Portable-$processor.zip"
$fullName = "OddExplorer-Update-$version-$Rid-full.nupkg"
$deltaName = "OddExplorer-Update-$version-$Rid-delta.nupkg"

$setup = Get-ChildItem $Out -Filter '*-Setup.exe' | Select-Object -First 1
$portable = Get-ChildItem $Out -Filter '*-Portable.zip' | Select-Object -First 1
$full = Get-ChildItem $Out -Filter '*-full.nupkg' | Select-Object -First 1
$delta = Get-ChildItem $Out -Filter '*-delta.nupkg' | Select-Object -First 1
$setupOldName = $setup.Name
$portableOldName = $portable.Name
$fullOldName = $full.Name
$deltaOldName = $delta.Name

Move-Item -LiteralPath $setup.FullName -Destination (Join-Path $Out $setupName) -Force
Move-Item -LiteralPath $portable.FullName -Destination (Join-Path $Out $portableName) -Force
Move-Item -LiteralPath $full.FullName -Destination (Join-Path $Out $fullName) -Force
if ($delta) { Move-Item -LiteralPath $delta.FullName -Destination (Join-Path $Out $deltaName) -Force }

foreach ($releasesFile in Get-ChildItem $Out -Filter 'RELEASES-*') {
  $lines = @(Get-Content -LiteralPath $releasesFile.FullName | Where-Object { $_ -like "*-$version-*" })
  $content = ($lines -join "`n").Replace($fullOldName, $fullName)
  if ($delta) { $content = $content.Replace($deltaOldName, $deltaName) }
  Set-Content -LiteralPath $releasesFile.FullName -Value $content -NoNewline -Encoding utf8
}

foreach ($releaseJsonFile in Get-ChildItem $Out -Filter 'releases.*.json') {
  $releaseJson = Get-Content -LiteralPath $releaseJsonFile.FullName -Raw | ConvertFrom-Json
  $releaseJson.Assets = @($releaseJson.Assets | Where-Object Version -eq $version)
  foreach ($asset in $releaseJson.Assets) {
    if ($asset.FileName -eq $fullOldName) { $asset.FileName = $fullName }
    if ($delta -and $asset.FileName -eq $deltaOldName) { $asset.FileName = $deltaName }
  }
  $releaseJson | ConvertTo-Json -Depth 20 -Compress | Set-Content -LiteralPath $releaseJsonFile.FullName -NoNewline -Encoding utf8
}

foreach ($assetsJsonFile in Get-ChildItem $Out -Filter 'assets.*.json') {
  $assetsJson = Get-Content -LiteralPath $assetsJsonFile.FullName -Raw | ConvertFrom-Json
  foreach ($asset in @($assetsJson)) {
    if ($asset.RelativeFileName -eq $setupOldName) { $asset.RelativeFileName = $setupName }
    if ($asset.RelativeFileName -eq $portableOldName) { $asset.RelativeFileName = $portableName }
    if ($asset.RelativeFileName -eq $fullOldName) { $asset.RelativeFileName = $fullName }
    if ($delta -and $asset.RelativeFileName -eq $deltaOldName) { $asset.RelativeFileName = $deltaName }
  }
  $assetsJson | ConvertTo-Json -Depth 20 -Compress | Set-Content -LiteralPath $assetsJsonFile.FullName -NoNewline -Encoding utf8
}

Get-ChildItem $Out | Format-Table Name, Length
