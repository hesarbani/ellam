[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)] [string] $Server,
    [Parameter(Mandatory)] [string] $BackupFile,
    [Parameter(Mandatory)] [string] $TargetDatabase,
    [string] $ExpectedDatabase,
    [switch] $ConfirmRestore
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/DatabaseCommon.ps1"
if (!$ConfirmRestore) { throw 'Specify -ConfirmRestore for a new staging database.' }
if ($TargetDatabase -notmatch '\AEllamRestore_[A-Za-z0-9_-]{1,100}\z') { throw 'Only fresh EllamRestore_ staging databases are permitted.' }
$path = Get-EllamBackupPath $BackupFile
if (!$PSCmdlet.ShouldProcess("$Server/$TargetDatabase", 'Restore backup into new staging files and check database integrity')) { return }
$connection = Open-EllamMaintenanceConnection $Server
try {
    $paths = Invoke-EllamMaintenanceSql $connection @"
IF DB_ID(@target) IS NOT NULL THROW 51000, 'Staging database already exists.', 1;
SELECT SERVERPROPERTY('InstanceDefaultDataPath') AS DataPath, SERVERPROPERTY('InstanceDefaultLogPath') AS LogPath;
"@ @{target=$TargetDatabase}
    $backups = @(Invoke-EllamMaintenanceSql $connection 'RESTORE HEADERONLY FROM DISK=@path;' @{path=$path})
    if ($backups.Count -ne 1 -or $backups[0].BackupType -ne 1 -or $backups[0].HasBackupChecksums -ne $true -or $backups[0].IsDamaged) {
        throw 'Expected a single checksummed full backup.'
    }
    if ($ExpectedDatabase -and $ExpectedDatabase -cne $backups[0].DatabaseName) { throw 'Backup source mismatch.' }
    $files = @(Invoke-EllamMaintenanceSql $connection 'RESTORE FILELISTONLY FROM DISK=@path;' @{path=$path})
    if (!$files.Count) { throw 'Empty backup file list.' }
    $stem = 'EllamRestore_' + [guid]::NewGuid().ToString('N')
    $moves = foreach ($file in $files) {
        if ($file.Type -notin 'D','L' -or !$file.IsPresent) { throw 'Unsupported backup file type or missing file.' }
        $folder = if ($file.Type -eq 'L') { $paths.LogPath } else { $paths.DataPath }
        if ([string]::IsNullOrWhiteSpace([string]$folder)) { throw 'Instance default data and log paths required.' }
        $extension = if ($file.Type -eq 'L') { 'ldf' } elseif ($file.FileId -eq 1) { 'mdf' } else { 'ndf' }
        $physical = [IO.Path]::Combine($folder, "$stem-$([long]$file.FileId).$extension")
        $logical = $file.LogicalName.Replace("'", "''")
        "MOVE N'$logical' TO N'$($physical.Replace("'","''"))'"
    }
    $options = $moves -join ', '
    $null = Invoke-EllamMaintenanceSql $connection "RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM, $options;" @{path=$path}
    $null = Invoke-EllamMaintenanceSql $connection @"
IF DB_ID(@target) IS NOT NULL THROW 51000, 'Staging database already exists.', 1;
RESTORE DATABASE [$TargetDatabase] FROM DISK=@path WITH RECOVERY, CHECKSUM, $options;
"@ @{path=$path;target=$TargetDatabase}
    $errors = @(Invoke-EllamMaintenanceSql $connection "DBCC CHECKDB (N'$TargetDatabase') WITH NO_INFOMSGS, ALL_ERRORMSGS, TABLERESULTS;")
    if ($errors.Count) { throw 'Staging database integrity check failed.' }
    [pscustomobject]@{ Database=$TargetDatabase; Source=$backups[0].DatabaseName; Checked=$true; FileCount=$files.Count }
} finally { $connection.Dispose() }
