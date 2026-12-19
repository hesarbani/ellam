[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)] [string] $Server,
    [Parameter(Mandatory)] [string] $Database,
    [Parameter(Mandatory)] [string] $BackupDirectory,
    [switch] $NoCompression
)

$ErrorActionPreference = 'Stop'
. "$PSScriptRoot/DatabaseCommon.ps1"
if ($Database -notmatch '\A[A-Za-z0-9_-]{1,128}\z') { throw 'Invalid database name.' }
$directory = Get-EllamBackupPath $BackupDirectory
$stamp = [DateTime]::UtcNow.ToString('yyyyMMdd-HHmmss')
$path = [IO.Path]::Combine($directory, "$Database-$stamp-$([guid]::NewGuid().ToString('N')).bak")
if (!$PSCmdlet.ShouldProcess("$Server/$Database", "Create verified backup $path")) { return }
$connection = Open-EllamMaintenanceConnection $Server
try {
    $edition = Invoke-EllamMaintenanceSql $connection "SELECT CAST(SERVERPROPERTY('EngineEdition') AS int) AS Engine"
    $compression = if ($NoCompression -or $edition.Engine -eq 4) { 'NO_COMPRESSION' } else { 'COMPRESSION' }
    $null = Invoke-EllamMaintenanceSql $connection "BACKUP DATABASE [$Database] TO DISK=@path WITH COPY_ONLY,$compression,CHECKSUM,NOINIT;" @{path=$path}
    $null = Invoke-EllamMaintenanceSql $connection 'RESTORE VERIFYONLY FROM DISK=@path WITH CHECKSUM;' @{path=$path}
    [pscustomobject]@{ Database=$Database; BackupPath=$path; Verified=$true; VerifiedAtUtc=[DateTime]::UtcNow }
} finally { $connection.Dispose() }
