# Isolated drill. Never accepts an external server or database name.
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/DatabaseCommon.ps1"
$server = '(localdb)\MSSQLLocalDB'
$id = [guid]::NewGuid().ToString('N')
$source = "EllamDrill_$id"
$target = "EllamRestore_$id"
$connection = Open-EllamMaintenanceConnection $server
$created = @()
$backup = $null
$timer = [Diagnostics.Stopwatch]::StartNew()
try {
    $null = Invoke-EllamMaintenanceSql $connection "CREATE DATABASE [$source];"
    $created += $source
    $null = Invoke-EllamMaintenanceSql $connection "CREATE TABLE [$source].dbo.Probe (Marker uniqueidentifier NOT NULL); INSERT [$source].dbo.Probe VALUES (@marker);" @{marker=[guid]$id}
    $backup = & "$PSScriptRoot/Backup-EllamDatabase.ps1" -Server $server -Database $source -BackupDirectory $env:TEMP
    if (!$backup.Verified) { throw 'Backup not verified.' }
    $params = @{Server=$server; BackupFile=$backup.BackupPath; TargetDatabase=$target; ConfirmRestore=$true; ExpectedDatabase=$source}
    & "$PSScriptRoot/Restore-EllamDatabase.ps1" @params -WhatIf
    $restored = & "$PSScriptRoot/Restore-EllamDatabase.ps1" @params
    if (!$restored.Checked -or $restored.FileCount -lt 2) { throw 'Restore checks missing.' }
    $created += $target
    $blocked = $false
    try { & "$PSScriptRoot/Restore-EllamDatabase.ps1" @params }
    catch { if ($_.Exception.Message -like '*Staging database already exists*') { $blocked = $true } else { throw } }
    if (!$blocked) { throw 'Existing staging database not protected.' }
    foreach ($db in $created) {
        $row = Invoke-EllamMaintenanceSql $connection "SELECT Marker FROM [$db].dbo.Probe"
        if ($row.Marker -ne [guid]$id) { throw 'Restored data mismatch.' }
    }
    Write-Output "LocalDB backup verification, restore, CHECKDB, source/target match and overwrite refusal passed in $($timer.Elapsed.TotalSeconds) seconds."
} finally {
    try {
        foreach ($db in $created) {
            if ($db -notmatch '\AEllam(Drill|Restore)_[a-f0-9]{32}\z' -or !$db.EndsWith($id)) { throw 'Unexpected drill name.' }
            $null = Invoke-EllamMaintenanceSql $connection "DROP DATABASE [$db];"
        }
        if ($backup -and [IO.Path]::GetDirectoryName($backup.BackupPath) -eq [IO.Path]::GetFullPath($env:TEMP).TrimEnd('\') -and [IO.Path]::GetFileName($backup.BackupPath) -like "$source-*.bak") {
            Remove-Item -LiteralPath $backup.BackupPath
        }
    } finally { $connection.Dispose() }
}
