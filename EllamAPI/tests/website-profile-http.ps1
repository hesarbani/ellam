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
        $url = "$base/sources/$($source.id)/website-profiles"
        $rules = '{"schemaVersion":1,"pageTypes":[{"name":"detail","urlPrefix":"/item/"}],"fields":[{"name":"phone","method":"css","selector":".phone"}]}'
        $invalid = '{"schemaVersion":1,"pageTypes":[],"fields":[],"code":"unsafe"}'
        ExpectCode { PostJson "$url/" @{ rulesJson=$invalid } } 400
        $body = @{ rulesJson=$rules } | ConvertTo-Json -Compress
        ExpectCode { Invoke-RestMethod "$url/" -Headers $headers -WebSession $analystSession } 403
        ExpectCode { Invoke-RestMethod "$url/" -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body $body } 403
        $first = PostJson "$url/" @{ rulesJson=$rules }
        $second = PostJson "$url/" @{ rulesJson=$rules }
        if ($first.version -ne 1 -or $second.version -ne 2 -or $first.id -eq $second.id -or $first.isActive -or $second.isActive) { throw 'Profile version allocation failed.' }
        Write-Output 'Approving first and second versions.'
        $firstApproved = PostJson "$url/$($first.id)/approve" @{}
        if (!$firstApproved.isActive -or !$firstApproved.approvedBy) { throw 'First approval failed.' }
        ExpectCode { Invoke-RestMethod "$url/$($second.id)/approve" -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body '{}' } 403
        $secondApproved = PostJson "$url/$($second.id)/approve" @{}
        if (!$secondApproved.isActive) { throw 'Second approval failed.' }
        $old = Invoke-RestMethod "$url/$($first.id)" -Headers $headers -WebSession $owner
        if ($old.isActive -or $old.rulesJson -ne $rules) { throw 'Previous version was modified or remains active.' }
        Write-Output 'Rolling back to first version.'
        $rolledBack = PostJson "$url/$($first.id)/approve" @{}
        $list = Invoke-RestMethod "$url/?page=1&pageSize=1" -Headers $headers -WebSession $owner
        if (!$rolledBack.isActive -or $list.totalCount -ne 2 -or @($list.items).Count -ne 1 -or $list.items[0].version -ne 2 -or $list.items[0].isActive) { throw 'Rollback or pagination failed.' }
        Write-Output 'Checking suspended and changed source.'
        $suspended = PostJson "$base/sources/$($source.id)/suspend" @{ revision=$approved.revision }
        ExpectCode { PostJson "$url/$($second.id)/approve" @{} } 409
        $updated = Invoke-RestMethod "$base/sources/$($source.id)" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body (@{ name='Profile fixture'; baseUrl='https://example.com/'; notes='Changed fixture'; revision=$suspended.revision } | ConvertTo-Json -Compress)
        $reapproved = PostJson "$base/sources/$($source.id)/approve-access" @{ revision=$updated.revision; evidence='Fixture renewed'; termsReviewed=$true }
        ExpectCode { PostJson "$url/$($second.id)/approve" @{} } 409
        Write-Output 'Website profile HTTP/SQL checks passed.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    $connection = [System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True')
    try { $connection.Open(); $command=$connection.CreateCommand(); $command.CommandText="IF DB_ID(N'$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
}
