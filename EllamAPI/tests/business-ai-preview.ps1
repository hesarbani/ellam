param([switch]$LocalDB, [string]$ApiDll)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$testDb = 'EllamDiscoveryTest_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($testDb + '.out.log')
$err = Join-Path $env:TEMP ($testDb + '.err.log')
$process = $null
$saved = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default','AiSettings__Directory')) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'fixture-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    $env:AiSettings__Directory = Join-Path $env:TEMP $testDb
    if (!$ApiDll) { $ApiDll=Join-Path $root '.ai-build-check/EllamAPI.dll' }
    Push-Location $api
    try {
        & dotnet $ApiDll --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Database initialization failed.' }
        $process = Start-Process dotnet -ArgumentList @($ApiDll,'--urls','http://127.0.0.1:5172') -WorkingDirectory $api -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError $err
        $ready = $false
        for ($i=0; $i -lt 60; $i++) { try { if ((Invoke-WebRequest 'http://127.0.0.1:5172/health/ready' -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready=$true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API not ready.' }
        $base='http://127.0.0.1:5172/api/v1'; $headers=@{Origin='http://localhost:3000'}
        $login=@{username=$env:Bootstrap__Username;password=$env:Bootstrap__Password} | ConvertTo-Json -Compress
        $null=Invoke-RestMethod "$base/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable session
        $analyst=@{username='fixture-analyst';password=$env:Bootstrap__Password;role='Analyst'} | ConvertTo-Json -Compress
        $null=Invoke-RestMethod "$base/users" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $analyst
        $analystLogin=@{username='fixture-analyst';password=$env:Bootstrap__Password} | ConvertTo-Json -Compress
        $null=Invoke-RestMethod "$base/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $analystLogin -SessionVariable analystSession
        function PostJson([string]$uri, $body) { Invoke-RestMethod $uri -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body ($body | ConvertTo-Json -Compress) }
        function ExpectCode([scriptblock]$call, [int]$code) { try { & $call | Out-Null; throw "Expected HTTP $code" } catch { if (!$_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne $code) { throw } } }
        $source=PostJson "$base/sources/" @{name='AI fixture';baseUrl='https://example.com/';notes='fixture'}
        $approved=PostJson "$base/sources/$($source.id)/approve-access" @{revision=$source.revision;evidence='Fixture';termsReviewed=$true}
        $org=PostJson "$base/sources/$($source.id)/discoveries" @{url='https://example.com/business';name='Fixture';city='';phone=''}
        $route="$base/organizations/$($org.organization.id)/ai-analysis-preview"
        $body=@{allowExternalTransfer=$false} | ConvertTo-Json -Compress
        ExpectCode { Invoke-RestMethod $route -Method Post -ContentType 'application/json' -Body $body } 401
        ExpectCode { Invoke-RestMethod $route -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body $body } 403
        $config=@{provider='OpenAI';model='test-model';apiKey='test-key'} | ConvertTo-Json -Compress
        ExpectCode { Invoke-RestMethod "$base/settings/ai/" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $config } 400
        ExpectCode { PostJson $route @{allowExternalTransfer=$false} } 409
        $before=Invoke-RestMethod "$base/organizations/$($org.organization.id)" -Headers $headers -WebSession $session
        if ($before.name -ne 'Fixture' -or $before.address) { throw 'Unexpected database modification.' }
        $null=PostJson "$base/sources/$($source.id)/suspend" @{revision=$approved.revision}
        ExpectCode { PostJson $route @{allowExternalTransfer=$true} } 409
        Write-Output 'AI preview HTTP authorization, cloud rejection, source state and persistence checks passed.'

    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    $connection=[System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Trusted_Connection=True;TrustServerCertificate=True")
    try { $connection.Open(); $command=$connection.CreateCommand(); $command.CommandText="IF DB_ID(N'$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    if ($env:AiSettings__Directory -and (Test-Path -LiteralPath $env:AiSettings__Directory)) { $settingsFile = Join-Path $env:AiSettings__Directory 'ai-settings.bin'; if (Test-Path -LiteralPath $settingsFile) { Remove-Item -LiteralPath $settingsFile -Force }; Remove-Item -LiteralPath $env:AiSettings__Directory -Force }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
}
