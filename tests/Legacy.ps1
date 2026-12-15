$ErrorActionPreference = 'Stop'
# Exercise the original engine with only the temporary test paths. Do not call the menu.
$bat = [IO.File]::ReadAllText((Join-Path $PSScriptRoot '..\legacy\GTNH-Client-Migrate.bat'))
$start = $bat.IndexOf('$migrationEngine =')
$end = $bat.IndexOf('if ([Console]::IsInputRedirected)')
if ($start -lt 0 -or $end -le $start) { throw 'BAT engine not found' }
. ([ScriptBlock]::Create($bat.Substring($start, $end - $start)))
function Read-Host { 'Y' }
if ($env:TEST_BACKUP) {
    & $migrationEngine -TargetInstance $env:TEST_TARGET -Rollback $env:TEST_BACKUP
} else {
    & $migrationEngine -SourceInstance $env:TEST_SOURCE -TargetInstance $env:TEST_TARGET -Apply
}
