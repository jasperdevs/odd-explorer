<#
Measures OddExplorer's engine beside Everything (voidtools) on the same made-up files, in turns, on a machine that
belongs to nobody: a GitHub runner. NEVER run this on someone's own computer: it downloads and starts another program.
It is called by .github/workflows/speed.yml and has not run yet; what could not be confirmed from Everything's
documentation is marked "to check" below.

What is measured, the same way for both, from outside:
  1. From starting the program until every file and folder of the tree is in its index.
     Everything is told to index this one folder (its settings "folders="), so both walk the same folder. Its usual
     way, reading the file table of a whole NTFS drive as administrator, is a different job and is not measured here.
  2. The memory of the process when all of it is in (private bytes). Ours is the measuring program with the engine
     in it, .NET runtime included, not the whole app.
  3. One question from the command line to the running program and its answer (es.exe / oddexplorer), if -OddCommand is given.
A key press inside the two windows cannot be measured from outside without measuring the remote control instead.
#>
param(
    [Parameter(Mandatory)][string]$Tree,          # the made-up tree: <temp>\oddexplorer-... made by `speed tree`
    [Parameter(Mandatory)][string]$Bench,         # OddExplorer.Bench.dll, Release
    [Parameter(Mandatory)][string]$Work,          # an empty folder for the download and Everything's own files
    [int]$Rounds = 5,
    [string]$EverythingZip = 'https://www.voidtools.com/Everything-1.4.1.1032.x64.zip',
    [string]$EsZip = 'https://www.voidtools.com/ES-1.1.1.40.x64.zip',
    [string]$OddCommand = '',                     # the oddexplorer program, when its search command is to be measured
    [string[]]$OddArguments = @(),                # its arguments; {query} and {data} are filled in
    [string]$Out = ''
)
$ErrorActionPreference = 'Stop'
$instance = 'oddspeed'
$queries = @('report', 'invoice 2023', 'holiday photo', 'img_20', 'budget', 'readme')

function Middle([double[]]$values) {
    $sorted = $values | Sort-Object
    if ($sorted.Count -eq 0) { return 0 }
    if ($sorted.Count % 2) { return $sorted[($sorted.Count - 1) / 2] }
    return ($sorted[$sorted.Count / 2 - 1] + $sorted[$sorted.Count / 2]) / 2
}

# ---- get Everything ----
New-Item -ItemType Directory -Force $Work | Out-Null
$folder = Join-Path $Work 'everything'
New-Item -ItemType Directory -Force $folder | Out-Null
foreach ($url in @($EverythingZip, $EsZip)) {
    $zip = Join-Path $Work ([IO.Path]::GetFileName($url))
    Invoke-WebRequest $url -OutFile $zip
    "{0}  SHA-256 {1}" -f [IO.Path]::GetFileName($url), (Get-FileHash $zip -Algorithm SHA256).Hash
    Expand-Archive $zip -DestinationPath $folder -Force
}
$everything = Join-Path $folder 'Everything.exe'
$es = Join-Path $folder 'es.exe'
if (-not (Test-Path $everything) -or -not (Test-Path $es)) { throw "Everything.exe or es.exe is not in the downloads." }
$ini = Join-Path $folder 'speed.ini'
$db = Join-Path $folder 'speed.db'
# To check on the first run: the section name and that these keys are read from a file given with -config.
@"
[Everything]
auto_include_fixed_volumes=0
auto_include_removable_volumes=0
auto_include_fixed_refs_volumes=0
auto_include_removable_refs_volumes=0
auto_include_fixed_fat_volumes=0
auto_include_removable_fat_volumes=0
check_for_updates_on_startup=0
index_size=1
index_date_modified=1
folders=$Tree
folder_monitor_changes=1
"@ | Set-Content -Path $ini -Encoding utf8

$expected = 0
foreach ($entry in [IO.Directory]::EnumerateFileSystemEntries($Tree, '*', [IO.SearchOption]::AllDirectories)) { $expected++ }
"The tree holds $expected files and folders."

function Start-Everything {
    if (Test-Path $db) { Remove-Item $db -Force }
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = Start-Process -FilePath $everything -ArgumentList @('-instance', $instance, '-config', "`"$ini`"", '-db', "`"$db`"", '-startup') -PassThru
    $count = 0
    while ($watch.Elapsed.TotalSeconds -lt 600) {
        $text = & $es -instance $instance -get-result-count 2>$null
        if ($LASTEXITCODE -eq 0 -and $text -match '^\s*(\d+)\s*$') { $count = [int]$Matches[1] }
        if ($count -ge $expected) { break }
        Start-Sleep -Milliseconds 50
    }
    $seconds = $watch.Elapsed.TotalSeconds
    # By name: the program may hand over to another process of itself.
    $memory = (Get-Process -Name Everything -ErrorAction SilentlyContinue | Measure-Object PrivateMemorySize64 -Sum).Sum / 1MB
    [pscustomobject]@{ Process = $process; Seconds = $seconds; Count = $count; Memory = $memory }
}

function Stop-Everything($process) {
    & $everything -instance $instance -exit | Out-Null
    if (-not $process.WaitForExit(30000)) { Stop-Process -Id $process.Id -Force }
}

function Start-Odd {
    $data = "$Tree-data"
    $start = [Diagnostics.ProcessStartInfo]::new('dotnet')
    foreach ($word in @($Bench, 'speed', 'serve', $Tree)) { $start.ArgumentList.Add($word) }
    $start.RedirectStandardOutput = $true
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $process = [Diagnostics.Process]::Start($start)
    do { $line = $process.StandardOutput.ReadLine() } while ($null -ne $line -and $line -notmatch '^ready ')
    $seconds = $watch.Elapsed.TotalSeconds
    if ($line -notmatch '^ready (\d+) (\d+) ') { throw "The engine did not get ready." }
    $process.Refresh()
    [pscustomobject]@{ Process = $process; Seconds = $seconds; Count = [int]$Matches[1] + [int]$Matches[2]; Data = $data; Memory = $process.PrivateMemorySize64 / 1MB }
}

function Stop-Odd($odd) {
    New-Item -ItemType File -Force (Join-Path $odd.Data 'stop') | Out-Null
    if (-not $odd.Process.WaitForExit(30000)) { $odd.Process.Kill($true) }
}

# ---- 1. building the index, in turns ----
$everythingBuild = @(); $oddBuild = @(); $everythingMemory = @(); $oddMemory = @(); $everythingCount = 0; $oddCount = 0
for ($round = 1; $round -le $Rounds; $round++) {
    $run = Start-Everything
    $everythingBuild += $run.Seconds; $everythingMemory += $run.Memory; $everythingCount = $run.Count
    Stop-Everything $run.Process
    $odd = Start-Odd
    $oddBuild += $odd.Seconds; $oddMemory += $odd.Memory; $oddCount = $odd.Count
    Stop-Odd $odd
    "round $round`: Everything $([math]::Round($run.Seconds, 2)) s ($($run.Count) entries), OddExplorer $([math]::Round($odd.Seconds, 2)) s ($($odd.Count) entries)"
}
if ($everythingCount -lt $expected) { Write-Warning "Everything listed $everythingCount of $expected entries: its time is not a time for the whole tree." }

# ---- 2. one question from the command line ----
$everythingAsk = @(); $oddAsk = @()
if ($OddCommand) {
    $run = Start-Everything
    $odd = Start-Odd
    try {
        for ($round = 0; $round -le $Rounds; $round++) {
            foreach ($query in $queries) {
                $watch = [Diagnostics.Stopwatch]::StartNew()
                & $es -instance $instance -n 50 $query | Out-Null
                $a = $watch.Elapsed.TotalMilliseconds
                $arguments = $OddArguments | ForEach-Object { $_.Replace('{query}', $query).Replace('{data}', $odd.Data) }
                $watch.Restart()
                & $OddCommand @arguments | Out-Null
                $b = $watch.Elapsed.TotalMilliseconds
                if ($round -gt 0) { $everythingAsk += $a; $oddAsk += $b }   # the first round only warms both up
            }
        }
    }
    finally {
        Stop-Odd $odd
        Stop-Everything $run.Process
    }
}

# ---- the result ----
$version = (& $es -get-everything-version 2>$null) -join ' '
if (-not $version) { $version = [IO.Path]::GetFileNameWithoutExtension($EverythingZip) }
$cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name
$lines = @(
    "| Indexing $expected made-up files and folders | Time |",
    "|---|---|",
    "| OddExplorer (this commit) | $([math]::Round((Middle $oddBuild), 2)) s |",
    "| Everything $version, set to index this folder | $([math]::Round((Middle $everythingBuild), 2)) s |",
    "",
    "| Memory of the process with these $expected entries in its index | Private bytes |",
    "|---|---|",
    "| OddExplorer's engine in a .NET process (not the whole app) | $([math]::Round((Middle $oddMemory), 0)) MB |",
    "| Everything $version | $([math]::Round((Middle $everythingMemory), 0)) MB |",
    ""
)
if ($oddAsk.Count -gt 0) {
    $lines += @(
        "| One question from the command line, answered by the running program | Time |",
        "|---|---|",
        "| oddexplorer | $([math]::Round((Middle $oddAsk), 0)) ms |",
        "| es.exe | $([math]::Round((Middle $everythingAsk), 0)) ms |",
        ""
    )
}
$lines += "Measured on $(Get-Date -Format 'MMMM d, yyyy') on a GitHub runner ($cpu, $([Environment]::ProcessorCount) logical processors, $([Environment]::OSVersion.VersionString)). The middle of $Rounds runs, in turns. Time from starting the program until every entry is in its index, looked at every 50 ms."
$lines | ForEach-Object { $_ }
if ($env:GITHUB_STEP_SUMMARY) { $lines | Add-Content $env:GITHUB_STEP_SUMMARY }
if ($Out) {
    [pscustomobject]@{
        entries = $expected; rounds = $Rounds; processor = $cpu; everything = $version
        oddexplorer_index_seconds = $oddBuild; everything_index_seconds = $everythingBuild
        oddexplorer_memory_mb = $oddMemory; everything_memory_mb = $everythingMemory
        oddexplorer_ask_ms = $oddAsk; everything_ask_ms = $everythingAsk
    } | ConvertTo-Json -Depth 4 | Set-Content $Out -Encoding utf8
}
