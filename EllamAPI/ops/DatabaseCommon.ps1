# Windows PowerShell 5.1, System.Data.SqlClient. No external SQL CLI.
function Open-EllamMaintenanceConnection([string]$Server) {
    $local = $Server -match '\A\(localdb\)\\[A-Za-z0-9_-]+\z'
    $builder = [System.Data.SqlClient.SqlConnectionStringBuilder]::new()
    $builder['Data Source'] = $Server
    $builder['Initial Catalog'] = 'master'
    $builder['Application Name'] = 'Ellam database maintenance'
    $builder['Encrypt'] = !$local
    $builder['TrustServerCertificate'] = $false
    $builder['Pooling'] = $false
    if (!$local -and ($env:ELLAM_SQL_PASSWORD -or $env:ELLAM_SQL_USER)) {
        if (!$env:ELLAM_SQL_PASSWORD -or !$env:ELLAM_SQL_USER) { throw 'Both SQL credentials are required.' }
        $builder['User ID'] = $env:ELLAM_SQL_USER
        $builder['Password'] = $env:ELLAM_SQL_PASSWORD
    } else {
        $builder['Integrated Security'] = $true
    }
    $connection = [System.Data.SqlClient.SqlConnection]::new($builder.ConnectionString)
    try { $connection.Open(); return $connection }
    catch { $connection.Dispose(); throw }
}

function Invoke-EllamMaintenanceSql($Connection, [string]$Query, [hashtable]$Values = @{}) {
    $command = $Connection.CreateCommand()
    try {
        $command.CommandTimeout = 3600
        $command.CommandText = $Query
        foreach ($key in $Values.Keys) {
            [void]$command.Parameters.AddWithValue("@$key", $Values[$key])
        }
        $table = [System.Data.DataTable]::new()
        $reader = $command.ExecuteReader()
        try {
            if ($reader.FieldCount) { $table.Load($reader) }
            while (!$reader.IsClosed -and $reader.NextResult()) { while ($reader.Read()) {} }
        } finally { $reader.Dispose() }
        return $table.Rows
    } finally { $command.Dispose() }
}

function Get-EllamBackupPath([string]$Path) {
    if ($Path -notmatch '\A(?:[a-z]:\\|\\\\[^\\]+\\[^\\]+\\)' -or $Path.IndexOfAny([char[]]"*?`r`n") -ge 0) {
        throw 'Use an absolute path on the SQL host or a UNC share.'
    }
    return [System.IO.Path]::GetFullPath($Path)
}
