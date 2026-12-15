$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$database = 'EllamLeaseMigration_' + [guid]::NewGuid().ToString('N')
$saved = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT')) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$sql = $null
try {
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$database;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    Push-Location $root
    try {
        & .\.tools\dotnet-ef.exe database update 20261129110217_AddJobReviewEvents --project Infrastrcuture --startup-project EllamAPI --no-build
        if ($LASTEXITCODE -ne 0) { throw 'Could not create pre-migration database.' }
        $sql = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        $sql.Open()
        $command = $sql.CreateCommand()
        $command.CommandText = "INSERT INTO [QueuedJobs] ([Id],[Kind],[IdempotencyKey],[Payload],[Status],[Attempts],[AvailableAt],[CreatedAt],[LeaseToken],[LeaseExpiresAt]) VALUES (NEWID(),N'legacy',N'one',N'{}',1,1,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET(),NEWID(),DATEADD(second,-1,SYSDATETIMEOFFSET()))"
        [void]$command.ExecuteNonQuery()
        $sql.Dispose(); $sql = $null
        & .\.tools\dotnet-ef.exe database update --project Infrastrcuture --startup-project EllamAPI --no-build
        if ($LASTEXITCODE -ne 0) { throw 'Could not apply lease policy migration.' }
        $sql = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        $sql.Open(); $command = $sql.CreateCommand()
        $command.CommandText = "SELECT [LeaseSafeToRetry] FROM [QueuedJobs] WHERE [Kind]=N'legacy'"
        if ($command.ExecuteScalar() -ne $false) { throw 'Legacy lease was not marked unsafe.' }
        Write-Output 'Lease policy migration preserves existing leases as unsafe.'
    } finally { Pop-Location }
} finally {
    if ($sql) { $sql.Dispose() }
    [System.Data.SqlClient.SqlConnection]::ClearAllPools()
    $master = [System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True')
    try {
        $master.Open(); $command = $master.CreateCommand()
        $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"
        [void]$command.ExecuteNonQuery()
    } finally { $master.Dispose() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
