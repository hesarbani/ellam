param([string]$Configuration = 'Audit')
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$testDb = 'EllamProfileTest_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($testDb + '.out.log')
$err = Join-Path $env:TEMP ($testDb + '.err.log')
$process = $null
$saved = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default')) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'profile-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    $dll = "bin\$Configuration\net10.0\EllamAPI.dll"
    Push-Location $api
    try {
        & dotnet $dll --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Fixture initialization failed. Build the chosen configuration after creating the migration.' }
        $listener = [System.Net.Sockets.TcpListener]::new([System.Net.IPAddress]::Loopback, 0)
        $listener.Start(); $port = $listener.LocalEndpoint.Port; $listener.Stop()
        $process = Start-Process dotnet -ArgumentList @($dll,'--urls',"http://127.0.0.1:$port") -WorkingDirectory $api -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError $err
        $origin = "http://127.0.0.1:$port"
        $ready = $false
        for ($i=0; $i -lt 100; $i++) { try { if ((Invoke-WebRequest "$origin/health/ready" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready=$true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Fixture API not ready.' }
        $base = "$origin/api/v1"; $headers = @{ Origin = 'http://localhost:3000' }
        $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable owner
        $analyst = @{ username='profile-analyst'; password=$env:Bootstrap__Password; role='Analyst' } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/users" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $analyst
        $analystLogin = @{ username='profile-analyst'; password=$env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $analystLogin -SessionVariable analystSession
        function PostJson([string]$uri, $body) { Invoke-RestMethod $uri -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body ($body | ConvertTo-Json -Compress -Depth 10) }
        function ExpectCode([scriptblock]$call, [int]$code) { try { & $call | Out-Null; throw "Expected HTTP $code" } catch { if (!$_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne $code) { throw } } }
        Write-Output 'Creating and approving fixture source.'
        $source = PostJson "$base/sources/" @{ name='Profile fixture'; baseUrl='https://example.com/'; notes='Synthetic source' }
        $approved = PostJson "$base/sources/$($source.id)/approve-access" @{ revision=$source.revision; evidence='Synthetic fixture'; termsReviewed=$true }
        $url = "$base/sources/$($source.id)/extracted-entities"
        $payload = @{ sourceRevision=$approved.revision; sourceUrl='https://example.com/list/1'; entityType='business'; sourceEntityKey='local-123'; publicInformationConfirmed=$true; fields=@(@{name='phone'; rawValue='02112345678'; normalizedValue='+982112345678'; evidence='phone: 02112345678'; method='fixture'; confidence=0.8}) }
        $body = $payload | ConvertTo-Json -Compress -Depth 10
        ExpectCode { Invoke-RestMethod "$url/" -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body $body } 403
        $payload.publicInformationConfirmed=$false; ExpectCode { PostJson "$url/" $payload } 400; $payload.publicInformationConfirmed=$true
        $payload.fields[0].evidence='no supporting quote'; ExpectCode { PostJson "$url/" $payload } 400; $payload.fields[0].evidence='phone: 02112345678'
        $first=PostJson "$url/" $payload
        $again=PostJson "$url/" $payload
        if ($first.id -ne $again.id -or $first.status -ne 'PendingReview') { throw 'Observation idempotency failed.' }
        $list=Invoke-RestMethod "$url/?page=1&pageSize=1" -Headers $headers -WebSession $owner
        if ($list.totalCount -ne 1 -or @($list.items).Count -ne 1) { throw 'Entity list failed.' }
        $fields=Invoke-RestMethod "$url/$($first.id)/fields?page=1&pageSize=10" -Headers $headers -WebSession $owner
        if ($fields.totalCount -ne 1 -or $fields.items[0].rawValue -ne '02112345678' -or $fields.items[0].reviewStatus -ne 'Pending') { throw 'Field persistence failed.' }
        $field=$fields.items[0]; $reviewUrl="$url/$($first.id)/fields/$($field.id)/review"
        $reviewBody=@{decision='Approved';revision=$field.revision} | ConvertTo-Json -Compress
        ExpectCode { Invoke-RestMethod $reviewUrl -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body $reviewBody } 403
        $approvedField=PostJson $reviewUrl @{decision='Approved';revision=$field.revision}
        if ($approvedField.reviewStatus -ne 'Approved' -or $approvedField.revision -ne 2) { throw 'Field approval failed.' }
        ExpectCode { PostJson $reviewUrl @{decision='Rejected';revision=1} } 409
        $rejectedField=PostJson $reviewUrl @{decision='Rejected';revision=2}
        if ($rejectedField.reviewStatus -ne 'Rejected' -or $rejectedField.revision -ne 3) { throw 'Field rejection failed.' }
        $payload.sourceEntityKey='local-456'; $second=PostJson "$url/" $payload
        if ($second.id -eq $first.id) { throw 'Different entities merged.' }
        $payload.sourceEntityKey='local-123'; $payload.fields[0].rawValue='02199999999'; $payload.fields[0].normalizedValue=$null; $payload.fields[0].evidence='phone: 02199999999'; $null=PostJson "$url/" $payload
        $fields=Invoke-RestMethod "$url/$($first.id)/fields?page=1&pageSize=10" -Headers $headers -WebSession $owner
        if ($fields.totalCount -ne 2) { throw 'Distinct values not retained.' }
        $payload.sourceUrl='https://outside.example/item'; ExpectCode { PostJson "$url/" $payload } 409
        $payload.sourceUrl='https://example.com/list/1'; $payload.sourceRevision=1; ExpectCode { PostJson "$url/" $payload } 409
        $sql = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        try { $sql.Open(); $cmd = $sql.CreateCommand(); $cmd.CommandText = 'SELECT COUNT(*) FROM ExtractedFieldReviewEvents'; if ($cmd.ExecuteScalar() -ne 2) { throw 'Review history missing.' } } finally { $sql.Dispose() }
        Write-Output 'Extracted entity HTTP/SQL checks passed.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    $connection = [System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True')
    try { $connection.Open(); $command=$connection.CreateCommand(); $command.CommandText="IF DB_ID(N'$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
}

