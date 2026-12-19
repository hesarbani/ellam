param([switch]$LocalDB)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$framework = ([xml](Get-Content -Raw (Join-Path $api 'EllamAPI.csproj'))).Project.PropertyGroup.TargetFramework
$database = 'EllamBootstrapTest_' + [guid]::NewGuid().ToString('N')
$processes = @()
$logs = @()
$names = @('ForwardedHeaders__KnownProxies__0','AiSettings__Directory','ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Frontend__Origin','Bootstrap__Username','Bootstrap__Password','Bootstrap__AllowWeakPassword','Logging__LogLevel__Default')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
function Invoke-CommandCheck([string]$argument, [bool]$success) {
    # Do not emit configuration or credentials in test output.
    $ErrorActionPreference = 'Continue'
    & dotnet (Join-Path $api "bin\Release\$framework\EllamAPI.dll") $argument 2>&1 | Out-Null
    if (($LASTEXITCODE -eq 0) -ne $success) { throw "Unexpected result for $argument" }
}
function Read-Counts {
    $sql = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=$database;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
    try {
        $sql.Open(); $command = $sql.CreateCommand()
        $command.CommandText = 'SELECT (SELECT COUNT(*) FROM AspNetUsers), (SELECT COUNT(*) FROM AspNetRoles), (SELECT COUNT(*) FROM AspNetUserRoles ur JOIN AspNetRoles r ON ur.RoleId = r.Id WHERE r.NormalizedName = ''OWNER'')'
        $reader = $command.ExecuteReader(); [void]$reader.Read()
        return @($reader.GetInt32(0), $reader.GetInt32(1), $reader.GetInt32(2))
    } finally { $sql.Dispose() }
}
try {
    $env:ForwardedHeaders__KnownProxies__0='127.0.0.1'
    $env:AiSettings__Directory=Join-Path $env:TEMP ('EllamTestSecrets_'+[guid]::NewGuid().ToString('N'))
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$database;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=False"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:Frontend__Origin = 'https://example.test'
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:Bootstrap__Username = 'bootstrap-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Bootstrap__AllowWeakPassword = 'false'
    $env:Logging__LogLevel__Default = 'Warning'
    Invoke-CommandCheck '--initialize-production' $false
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    Invoke-CommandCheck '--migrate' $true
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $validPassword = $env:Bootstrap__Password
    $env:Bootstrap__Password = 'weak'
    Invoke-CommandCheck '--initialize-production' $false
    $counts = Read-Counts
    if ($counts[0] -ne 0 -or $counts[1] -ne 0) { throw 'Invalid password did not roll back bootstrap roles and user' }
    $env:Bootstrap__Password = $validPassword
    $env:Bootstrap__AllowWeakPassword = 'true'
    Invoke-CommandCheck '--initialize-production' $false
    $env:Bootstrap__AllowWeakPassword = 'false'
    # Independent OS processes race for the same empty database. Only one may
    # commit, and the other must observe the owner after acquiring the lock.
    $dll = Join-Path $api "bin\Release\$framework\EllamAPI.dll"
    for ($i = 0; $i -lt 2; $i++) {
        $stdout = Join-Path $env:TEMP ($database + "_${i}.out")
        $stderr = Join-Path $env:TEMP ($database + "_${i}.err")
        $logs += @($stdout, $stderr)
        $process = Start-Process dotnet -ArgumentList @(('"' + $dll + '"'), '--initialize-production') -PassThru -WindowStyle Hidden -RedirectStandardOutput $stdout -RedirectStandardError $stderr
        # Retain a process handle before exit so Windows PowerShell can read ExitCode.
        $null = $process.Handle
        $processes += $process
    }
    foreach ($process in $processes) {
        if (!$process.WaitForExit(120000)) { throw 'Concurrent bootstrap process timed out' }
        $process.Refresh()
    }
    if (@($processes | Where-Object { $_.ExitCode -eq 0 }).Count -ne 1) {
        throw ('Expected exactly one concurrent bootstrap to succeed; exit codes: ' + (($processes | ForEach-Object { $_.ExitCode }) -join ','))
    }
    $env:Bootstrap__Username = 'another-owner'
    Invoke-CommandCheck '--initialize-production' $false
    $counts = Read-Counts
    if ($counts[0] -ne 1 -or $counts[1] -ne 6 -or $counts[2] -ne 1) { throw 'Unexpected owner or role state after bootstrap' }
    Write-Output 'Production bootstrap checks passed: migrations required, weak passwords rejected, rollback, concurrent bootstrap and repeat protection.'
} finally {
    foreach ($process in $processes) { if (!$process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() } }
    if ($database -notmatch '^EllamBootstrapTest_[a-f0-9]{32}$') { throw 'Unexpected test database name' }
    $sql = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
    try { $sql.Open(); $command = $sql.CreateCommand(); $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"; [void]$command.ExecuteNonQuery() } finally { $sql.Dispose() }
    foreach ($path in $logs) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
