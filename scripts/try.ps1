# Installs the packaged OddExplorer, uses it, takes pictures of what it shows, updates it and removes it again. For Actions,
# on a machine without anybody's files.
#
#   scripts/try.ps1 -Setup <setup.exe> -Update <full.nupkg> -Pictures <folder>
param(
    [Parameter(Mandatory)] [string] $Setup,
    [Parameter(Mandatory)] [string] $Update,
    [Parameter(Mandatory)] [string] $Pictures
)

$ErrorActionPreference = 'Stop'
$data = Join-Path $env:APPDATA 'OddExplorer'
$app = Join-Path $env:LOCALAPPDATA 'JasperDevs.OddExplorer'
$program = Join-Path $app 'current\OddExplorer.exe'
$commandFolder = Join-Path $app 'current\command'
$files = Join-Path $env:USERPROFILE 'Files'
if ((Test-Path $data) -or (Test-Path $app)) { throw "OddExplorer is already in use here: $data, $app" }

Add-Type -AssemblyName System.Windows.Forms, System.Drawing
New-Item -ItemType Directory -Force $Pictures | Out-Null

function Save-Look([string] $name, [int] $seconds) {
    Start-Sleep $seconds
    $screen = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $picture = [System.Drawing.Bitmap]::new($screen.Width, $screen.Height)
    $graphics = [System.Drawing.Graphics]::FromImage($picture)
    $graphics.CopyFromScreen($screen.Location, [System.Drawing.Point]::Empty, $screen.Size)
    $picture.Save((Join-Path $Pictures "$name.png"))
    $graphics.Dispose()
    $picture.Dispose()
}

function Fail([string] $what) {
    Save-Look 'failed' 0
    Get-ChildItem (Join-Path $data 'logs') -ErrorAction Ignore | Get-Content -Tail 60 | Write-Host
    Get-WinEvent -FilterHashtable @{ LogName = 'Application'; Level = 1, 2; StartTime = (Get-Date).AddMinutes(-5) } -ErrorAction Ignore |
        Select-Object -First 5 | ForEach-Object { Write-Host $_.ProviderName; Write-Host $_.Message }
    throw $what
}

function Assert-Runs([string] $when) { if (-not (Get-Process OddExplorer -ErrorAction Ignore)) { Fail "OddExplorer closed $when." } }

function Stop-App {
    Start-Process $program -ArgumentList '--quit' -Wait
    for ($i = 0; Get-Process OddExplorer -ErrorAction Ignore; $i++) {
        if ($i -ge 40) { Fail 'OddExplorer did not quit.' }
        Start-Sleep -Milliseconds 250
    }
}

# What a terminal gets that is opened now: the path as Windows has it, and not the one of this script.
function Get-NewPath { @('Machine', 'User' | ForEach-Object { [Environment]::GetEnvironmentVariable('Path', $_) }) -join ';' }

function Invoke-InNewTerminal {
    $before = $env:PATH
    $env:PATH = Get-NewPath
    try { & oddexplorer @args } finally { $env:PATH = $before }
}

function Assert-Command([string] $when) {
    $times = @([Environment]::GetEnvironmentVariable('Path', 'User') -split ';' | Where-Object { $_.TrimEnd('\') -eq $commandFolder }).Count
    if ($times -ne 1) { Fail "The command is $times times on the path $when." }
    $said = Invoke-InNewTerminal '--version'
    if ($LASTEXITCODE -ne 0 -or "$said" -notlike 'oddexplorer *') { Fail "A new terminal does not find the command $when, but: $said" }
}

function Assert-Finds([string] $words, [string] $name) {
    $found = Invoke-InNewTerminal 'search' $words
    if ("$found" -notlike "*$name*") { Fail "'$words' did not find '$name' but: $found" }
}

# A .NET that the machine has for building must not be the one that is found: nobody has these.
Get-ChildItem Env:DOTNET_ROOT* | Remove-Item

$run = Start-Process $Setup -ArgumentList '--silent' -Wait -PassThru
if ($run.ExitCode -ne 0 -or -not (Test-Path $program)) { throw "Setup ended with $($run.ExitCode)." }
Assert-Command 'after setup'
$clocks = 1..20 | ForEach-Object { $clock = [Diagnostics.Stopwatch]::StartNew(); Invoke-InNewTerminal '--version' | Out-Null; $clock.Elapsed.TotalMilliseconds } | Sort-Object
"The command starts in $([int](($clocks[9] + $clocks[10]) / 2)) ms (median of 20)"
Save-Look '1-first-start' 8
if (Get-Process OddExplorer -ErrorAction Ignore) { Stop-App }

& bash "$($PSScriptRoot -replace '\\', '/')/files.sh" ($files -replace '\\', '/')
if ($LASTEXITCODE -ne 0) { throw 'The files were not made.' }
New-Item -ItemType Directory -Force $data | Out-Null
@{ HasSetUp = $true; WriteDiagnosticLogs = $true; StayOpen = $true; Folders = @($files); ContentFolders = @("$files\Documents") } | ConvertTo-Json | Set-Content (Join-Path $data 'settings.json')

# How long it takes until the first window is there. The first start reads everything from the disk, the second is what people have.
foreach ($time in 1, 2, 3) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    $first = Start-Process $program -ArgumentList "`"$files`"" -PassThru
    while (-not $first.HasExited -and $first.MainWindowHandle -eq 0 -and $clock.Elapsed.TotalSeconds -lt 30) { Start-Sleep -Milliseconds 10; $first.Refresh() }
    "Start ${time}: $($clock.ElapsedMilliseconds) ms until the window"
    Stop-App
}

Start-Process $program -ArgumentList '--background'
Start-Sleep 6
Assert-Runs 'after its start'
$memory = [int]((Get-Process OddExplorer | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB)
"Memory when idle, with $((Get-ChildItem $files -Recurse).Count) files: $memory MB"
Start-Process $program -ArgumentList "`"$files\Documents\Taxes`""
Save-Look '2-folder' 4
$memory = [int]((Get-Process OddExplorer | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB)
"Memory with a folder open: $memory MB"
Start-Process $program -ArgumentList 'search', 'invoice'
Save-Look '2-search' 4
Start-Process $program -ArgumentList 'settings'
Save-Look '3-settings' 4
Assert-Runs 'in Settings'
Assert-Finds 'invoice' 'Invoice 2026-03 Lindner.txt'
Set-Content (Join-Path $files 'Documents\A brandnew note.txt') 'new'
Start-Sleep 3
Assert-Finds 'brandnew' 'A brandnew note.txt'

# The window and the command share the settings, the files, and what can be undone.
$copies = (New-Item -ItemType Directory -Force (Join-Path $files 'Copies')).FullName
Invoke-InNewTerminal copy (Join-Path $files 'Documents\A brandnew note.txt') -o $copies
Invoke-InNewTerminal delete (Join-Path $copies 'A brandnew note.txt')
if ((Get-ChildItem $copies).Count) { Fail 'The command did not delete the copy.' }
Invoke-InNewTerminal undo
if (-not (Test-Path (Join-Path $copies 'A brandnew note.txt'))) { Fail 'Undo did not bring the copy back from the Recycle Bin.' }
Invoke-InNewTerminal open $copies
if ($LASTEXITCODE -ne 0) { Fail 'The command could not open a folder in the window.' }
Save-Look '4-opened-by-command' 3
Invoke-InNewTerminal quit
for ($i = 0; Get-Process OddExplorer -ErrorAction Ignore; $i++) { if ($i -ge 40) { Fail 'OddExplorer did not quit when the command said so.' }; Start-Sleep -Milliseconds 250 }
Assert-Finds 'invoice' 'Invoice 2026-03 Lindner.txt' # from the saved list

$run = Start-Process (Join-Path $app 'Update.exe') -ArgumentList '--silent', 'apply', '--norestart', '--package', "`"$(Resolve-Path $Update)`"" -Wait -PassThru
if ($run.ExitCode -ne 0) { throw "The update ended with $($run.ExitCode)." }
Start-Process $program -ArgumentList '--background'
Start-Sleep 5
Assert-Runs 'after an update'
Assert-Command 'after an update'
Assert-Finds 'invoice' 'Invoice 2026-03 Lindner.txt'
Stop-App

$errors = Get-ChildItem (Join-Path $data 'logs') -ErrorAction Ignore | Get-Content | Select-String 'ERROR'
Copy-Item (Join-Path $data 'logs') (Join-Path $Pictures 'logs') -Recurse -ErrorAction Ignore
if ($errors) { $errors | ForEach-Object { $_.Line }; throw 'There are errors in the log.' }

$run = Start-Process (Join-Path $app 'Update.exe') -ArgumentList '--silent', 'uninstall' -Wait -PassThru
Start-Sleep 5
if (Test-Path $program) { throw 'The program is still there after removing it.' }
if ([Environment]::GetEnvironmentVariable('Path', 'User') -like "*$app*") { throw 'The command is still on the path after removing it.' }
# The list of the files, the settings and the logs say a lot about a person, so they go too.
foreach ($left in $data, (Join-Path $env:LOCALAPPDATA 'OddExplorer')) { if (Test-Path $left) { throw "Removing it left $left behind: $(Get-ChildItem $left -Recurse -Name)" } }
$start = (Get-ItemProperty 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run' -ErrorAction Ignore).OddExplorer
if ($start) { throw "Windows would still start it: $start" }
if (-not (Test-Path (Join-Path $files 'Documents\A brandnew note.txt'))) { throw 'Removing it took files along.' }
if ((Get-ItemProperty 'HKCU:\SOFTWARE\Classes\Directory\shell' -ErrorAction Ignore).'(default)' -like '*OddExplorer*') { throw 'Folders would still open with it.' }
'Installed, used, updated and removed.'
