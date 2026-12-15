[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $Server,
    [Parameter(Mandatory)] [string] $Database,
    [Parameter(Mandatory)] [string] $BackupDirectory
)

$ErrorActionPreference = 'Stop'
if ($Database -notmatch '^[A-Za-z0-9_-]{1,128}$') { throw 'Database name contains unsupported characters.' }
$resolvedDirectory = [System.IO.Path]::GetFullPath($BackupDirectory)
if (-not (Test-Path -LiteralPath $resolvedDirectory -PathType Container)) {
    New-Item -ItemType Directory -Path $resolvedDirectory | Out-Null
}
$stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
$backupPath = Join-Path $resolvedDirectory "$Database-$stamp.bak"
$backupSql = $backupPath.Replace("'", "''")
$sqlcmd = Get-Command sqlcmd -ErrorAction Stop

if ($env:ELLAM_SQL_PASSWORD) {
    if ([string]::IsNullOrWhiteSpace($env:ELLAM_SQL_USER)) { throw 'ELLAM_SQL_USER is required when ELLAM_SQL_PASSWORD is set.' }
    $previousSqlcmdPassword = $env:SQLCMDPASSWORD
    try {
        $env:SQLCMDPASSWORD = $env:ELLAM_SQL_PASSWORD
        & $sqlcmd.Source -S $Server -d master -U $env:ELLAM_SQL_USER -b -Q "BACKUP DATABASE [$Database] TO DISK = N'$backupSql' WITH COPY_ONLY, COMPRESSION, CHECKSUM, INIT, STATS = 10; RESTORE VERIFYONLY FROM DISK = N'$backupSql' WITH CHECKSUM;"
    } finally { $env:SQLCMDPASSWORD = $previousSqlcmdPassword }
} else {
    & $sqlcmd.Source -S $Server -d master -E -b -Q "BACKUP DATABASE [$Database] TO DISK = N'$backupSql' WITH COPY_ONLY, COMPRESSION, CHECKSUM, INIT, STATS = 10; RESTORE VERIFYONLY FROM DISK = N'$backupSql' WITH CHECKSUM;"
}
if ($LASTEXITCODE -ne 0) { throw "SQL backup/verification failed with exit code $LASTEXITCODE." }
Write-Output "Verified backup created: $backupPath"
