# Builds quietly and shows only what matters: pwsh -File tools/build.ps1 src/OddExplorer
param([Parameter(Mandatory)][string]$Project, [string]$Do = 'build', [string]$More = '', [int]$Seconds = 900)
$Root = Split-Path $PSScriptRoot
$log = Join-Path ([IO.Path]::GetTempPath()) "oddexplorer-build-$PID.log"
$hidden = Join-Path $Root '.claude/hidden.ps1'
$line = "dotnet $Do $Project -v q -nologo -maxcpucount:4 $More"
if (Test-Path $hidden) { & $hidden -Run $line -Folder $Root -TimeoutSeconds $Seconds -Log $log | Out-Null } else { Invoke-Expression "$line *> `"$log`"" }
$code = $LASTEXITCODE
Get-Content $log | Where-Object { $_ -match 'error|warning (CS|OB|NU)|Passed!|Failed|\[FAIL\]|Elapsed' } | ForEach-Object { ($_ -replace '\s\[[A-Z]:.*?\]$', '') -replace [regex]::Escape($Root + '\'), '' } | Sort-Object -Unique | ForEach-Object { if ($_.Length -gt 260) { $_.Substring(0, 260) } else { $_ } } | Select-Object -First 30
Remove-Item $log -ErrorAction SilentlyContinue
exit $code
