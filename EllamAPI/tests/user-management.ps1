param([switch]$LocalDB)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$framework = ([xml](Get-Content -Raw (Join-Path $api 'EllamAPI.csproj'))).Project.PropertyGroup.TargetFramework
$database = 'EllamUserTest_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($database + '.log')
$err = Join-Path $env:TEMP ($database + '.err')
$process = $null
$names = @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
function Expect-Status([int]$expected, [scriptblock]$action) {
    try { & $action | Out-Null } catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq $expected) { return }
        throw
    }
    throw "Expected HTTP $expected"
}
try {
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$database;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'test-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet "bin\Debug\$framework\EllamAPI.dll" --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Test initialization failed' }
        $process = Start-Process dotnet -ArgumentList @("bin\Debug\$framework\EllamAPI.dll",'--urls','http://127.0.0.1:5114') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
        $base = 'http://127.0.0.1:5114'
        $ready = $false
        for ($i = 0; $i -lt 80; $i++) { try { if ((Invoke-WebRequest "$base/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API did not start' }
        $headers = @{ Origin = 'http://localhost:3000' }
        $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable owner
        $me = Invoke-WebRequest "$base/api/v1/auth/me" -Headers $headers -WebSession $owner -UseBasicParsing
        if ($me.Headers['Cache-Control'] -notmatch 'no-store' -or $me.Headers['Access-Control-Allow-Origin'] -ne $headers.Origin) { throw 'Session cache or CORS policy failed' }
        $cookie = $owner.Cookies.GetCookies([uri]$base)['ellam_access']
        if (!$cookie.HttpOnly) {throw 'Session cookie missing HttpOnly'}
        $other = @{Origin='https://untrusted.invalid'}
        Expect-Status 403 { Invoke-WebRequest "$base/api/v1/auth/logout" -Method Post -Headers $other -WebSession $owner -UseBasicParsing }
        Expect-Status 403 { Invoke-WebRequest "$base/api/v1/auth/logout" -Method Post -WebSession $owner -UseBasicParsing }
        Expect-Status 403 { Invoke-WebRequest "$base/api/v1/auth/login/" -Method Post -Headers $other -ContentType 'application/json' -Body '{}' -UseBasicParsing }
        $list = Invoke-RestMethod "$base/api/v1/users" -Headers $headers -WebSession $owner
        $ownerId = @($list | Where-Object { $_.userName -eq 'test-owner' })[0].id
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable secondOwner
        $paged = Invoke-RestMethod "$base/api/v1/users/paged?page=1" -WebSession $owner
        if ($paged.items[0].activeSessions -ne 2) { throw 'Session count incorrect' }
        $revoked = Invoke-RestMethod "$base/api/v1/users/$ownerId/revoke-sessions" -Method Put -Headers $headers -WebSession $owner
        if ($revoked.revoked -ne 1) {throw 'Unexpected revocation count'}
        Expect-Status 401 {Invoke-WebRequest "$base/api/v1/auth/me" -WebSession $secondOwner -UseBasicParsing}
        $longUsername = @{ username = ('u' * 257); password = $env:Bootstrap__Password; role = 'Sales' } | ConvertTo-Json -Compress
        Expect-Status 400 { Invoke-WebRequest "$base/api/v1/users" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $longUsername -UseBasicParsing }
        $longPassword = @{ username = 'long-password'; password = ('p' * 1025); role = 'Sales' } | ConvertTo-Json -Compress
        Expect-Status 400 { Invoke-WebRequest "$base/api/v1/users" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $longPassword -UseBasicParsing }
        $salesBody = @{ username = 'test-sales'; password = $env:Bootstrap__Password; role = 'Sales' } | ConvertTo-Json -Compress
        $created = Invoke-RestMethod "$base/api/v1/users" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $salesBody
        $salesLogin = @{ username = 'test-sales'; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $salesLogin -SessionVariable sales
        Expect-Status 403 { Invoke-WebRequest "$base/api/v1/users/$ownerId/revoke-sessions" -Method Put -Headers $headers -WebSession $sales -UseBasicParsing }
        $newSalesPassword = $env:Bootstrap__Password + 'Changed9!'
        $badChange = @{ currentPassword = 'incorrect-current-password'; newPassword = $newSalesPassword } | ConvertTo-Json -Compress
        Expect-Status 400 { Invoke-WebRequest "$base/api/v1/auth/change-password" -Method Post -Headers $headers -WebSession $sales -ContentType 'application/json' -Body $badChange -UseBasicParsing }
        $validChange = @{ currentPassword = $env:Bootstrap__Password; newPassword = $newSalesPassword } | ConvertTo-Json -Compress
        $null = Invoke-WebRequest "$base/api/v1/auth/change-password" -Method Post -Headers $headers -WebSession $sales -ContentType 'application/json' -Body $validChange -UseBasicParsing
        Expect-Status 401 { Invoke-WebRequest "$base/api/v1/auth/me" -Headers $headers -WebSession $sales -UseBasicParsing }
        $salesLogin = @{ username = 'test-sales'; password = $newSalesPassword } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $salesLogin -SessionVariable sales
        $role = @{ role = 'Analyst' } | ConvertTo-Json -Compress
        Expect-Status 403 { Invoke-WebRequest "$base/api/v1/users/$($created.id)/role" -Method Put -Headers $headers -WebSession $sales -ContentType 'application/json' -Body $role -UseBasicParsing }
        $null = Invoke-WebRequest "$base/api/v1/users/$($created.id)/role" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $role -UseBasicParsing
        Expect-Status 401 { Invoke-WebRequest "$base/api/v1/auth/me" -WebSession $sales -UseBasicParsing }
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $salesLogin -SessionVariable analyst
        $disabled = @{ disabled = $true } | ConvertTo-Json -Compress
        $enabled = @{ disabled = $false } | ConvertTo-Json -Compress
        Expect-Status 409 { Invoke-WebRequest "$base/api/v1/users/$ownerId/role" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $role -UseBasicParsing }
        Expect-Status 409 { Invoke-WebRequest "$base/api/v1/users/$ownerId/availability" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $disabled -UseBasicParsing }
        Expect-Status 400 { Invoke-WebRequest "$base/api/v1/users/$($created.id)/availability" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body '{}' -UseBasicParsing }
        $null = Invoke-WebRequest "$base/api/v1/users/$($created.id)/availability" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $disabled -UseBasicParsing
        Expect-Status 401 { Invoke-WebRequest "$base/api/v1/auth/me" -WebSession $analyst -UseBasicParsing }
        Expect-Status 401 { Invoke-WebRequest "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $salesLogin -UseBasicParsing }
        $null = Invoke-WebRequest "$base/api/v1/users/$($created.id)/availability" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $enabled -UseBasicParsing
        Expect-Status 401 { Invoke-WebRequest "$base/api/v1/auth/me" -WebSession $analyst -UseBasicParsing }
        $again = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $salesLogin -SessionVariable activeAnalyst
        if ('Analyst' -notin $again.roles) { throw 'Role change did not persist' }
        # Login and password changes share a per-peer request budget. Let the
        # limiter reset before checking the separate account lockout threshold.
        Write-Output 'Owner session, role, disable and origin checks passed. Waiting for the login rate window.'
        Start-Sleep -Seconds 61
        for ($i=0; $i -lt 5; $i++) {
            Expect-Status 400 { Invoke-WebRequest "$base/api/v1/auth/change-password" -WebSession $activeAnalyst -Headers $headers -Method Post -ContentType 'application/json' -Body $badChange -UseBasicParsing }
        }
        Expect-Status 401 {Invoke-WebRequest "$base/api/v1/auth/me" -WebSession $activeAnalyst -UseBasicParsing}
        $paged = Invoke-RestMethod "$base/api/v1/users/paged?page=1&search=test-sales" -WebSession $owner
        if (!$paged.items[0].locked -or $paged.items[0].activeSessions -ne 0) {throw 'Temporary lock did not revoke the active session'}
        Write-Output 'User management checks passed: authorization, role changes, self-protection, disable/re-enable and session revocation.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    if ($database -notmatch '^EllamUserTest_[a-f0-9]{32}$') { throw 'Unexpected test database name' }
    $connection = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
