[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory)] [string] $Server,
    [Parameter(Mandatory)] [string] $BackupFile,
    [Parameter(Mandatory)] [string] $TargetDatabase,
    [switch] $ConfirmRestore
)

$ErrorActionPreference = 'Stop'
if (-not $ConfirmRestore) { throw 'Restore is destructive. Re-run with -ConfirmRestore after validating the backup and staging target.' }
if ($TargetDatabase -notmatch '^EllamRestore_[A-Za-z0-9_-]{1,100}$') { throw 'Restore target must use the isolated EllamRestore_ prefix; production database overwrite is blocked.' }
$resolvedBackup = (Resolve-Path -LiteralPath $BackupFile -ErrorAction Stop).Path
$sqlcmd = Get-Command sqlcmd -ErrorAction Stop
$backupSql = $resolvedBackup.Replace("'", "''")
$targetSql = $TargetDatabase.Replace(']', ']]')
$query = "RESTORE VERIFYONLY FROM DISK = N'$backupSql' WITH CHECKSUM; IF DB_ID(N'$TargetDatabase') IS NOT NULL THROW 51000, 'Restore target already exists; choose a fresh staging database.', 1; RESTORE DATABASE [$targetSql] FROM DISK = N'$backupSql' WITH RECOVERY, CHECKSUM, STATS = 10;"
if (-not $PSCmdlet.ShouldProcess("$Server/$TargetDatabase", 'Restore backup into isolated staging database')) { return }
if ($env:ELLAM_SQL_PASSWORD) {
    if ([string]::IsNullOrWhiteSpace($env:ELLAM_SQL_USER)) { throw 'ELLAM_SQL_USER is required when ELLAM_SQL_PASSWORD is set.' }
    $previousSqlcmdPassword = $env:SQLCMDPASSWORD
    try {
        $env:SQLCMDPASSWORD = $env:ELLAM_SQL_PASSWORD
        & $sqlcmd.Source -S $Server -d master -U $env:ELLAM_SQL_USER -b -Q $query
    } finally { $env:SQLCMDPASSWORD = $previousSqlcmdPassword }
} else {
    & $sqlcmd.Source -S $Server -d master -E -b -Q $query
}
if ($LASTEXITCODE -ne 0) { throw "SQL restore failed with exit code $LASTEXITCODE." }
Write-Output "Restore completed to staging database: $TargetDatabase"
