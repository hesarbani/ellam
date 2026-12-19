param([switch]$LocalDB)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName System.Net.Http
$api = Join-Path (Split-Path -Parent $PSScriptRoot) 'EllamAPI'
$database = 'EllamPasswordRace_' + [guid]::NewGuid().ToString('N')
$prefix = Join-Path $env:TEMP $database
$names = @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Bootstrap__AllowWeakPassword','Logging__LogLevel__Default')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$process = $null
$sql = $null
$client = $null
try {
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$database;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'race-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Bootstrap__AllowWeakPassword = 'false'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet 'bin\Release\net10.0\EllamAPI.dll' --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Test initialization failed' }
        $process = Start-Process dotnet -ArgumentList @('bin\Release\net10.0\EllamAPI.dll','--urls','http://127.0.0.1:5121') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput "$prefix.out" -RedirectStandardError "$prefix.err"
        $base = 'http://127.0.0.1:5121'
        $ready = $false
        for ($i = 0; $i -lt 80; $i++) { try { if ((Invoke-WebRequest "$base/health/live" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'API did not start' }
        $headers = @{ Origin = 'http://localhost:3000' }
        $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable owner
        $cookie = $owner.Cookies.GetCookies([uri]$base)['ellam_access'].Value
        if (!$cookie) { throw 'Login cookie missing' }
        $sql = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=$database;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
        $sql.Open(); $lock = $sql.CreateCommand()
        $lock.CommandText = "BEGIN TRANSACTION; DECLARE @r int; EXEC @r=sp_getapplock @Resource='Ellam.Accounts', @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=15000; IF @r < 0 THROW 51000, 'test lock failed', 1;"
        [void]$lock.ExecuteNonQuery()
        $handler = [System.Net.Http.HttpClientHandler]::new()
        $handler.UseCookies = $false
        $handler.UseProxy = $false
        $client = [System.Net.Http.HttpClient]::new($handler)
        $request = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "$base/api/v1/auth/change-password")
        $request.Headers.Add('Cookie', "ellam_access=$cookie")
        $request.Headers.Add('Origin', 'http://localhost:3000')
        $newPassword = 'Changed!' + [guid]::NewGuid().ToString('N') + 'A9'
        $body = @{ currentPassword = $env:Bootstrap__Password; newPassword = $newPassword } | ConvertTo-Json -Compress
        $request.Content = [System.Net.Http.StringContent]::new($body, [Text.Encoding]::UTF8, 'application/json')
        $pending = $client.SendAsync($request)
        # Verify that the API really passed JWT validation and is waiting for
        # the account lock before the session is revoked.
        $wait = $sql.CreateCommand()
        $wait.CommandText = "SELECT COUNT(*) FROM sys.dm_tran_locks WHERE resource_type='APPLICATION' AND resource_database_id=DB_ID() AND request_status='WAIT' AND resource_description LIKE '%Ellam.Accounts%'"
        $blocked = $false
        for ($i = 0; $i -lt 100; $i++) {
            if ($pending.IsCompleted) {
                if ($pending.IsFaulted) { throw $pending.Exception }
                throw "Password request completed before the lock race was established: $([int]$pending.Result.StatusCode)"
            }
            if ([int]$wait.ExecuteScalar() -gt 0) { $blocked = $true; break }
            Start-Sleep -Milliseconds 100
        }
        if (!$blocked) { throw 'Did not observe password request waiting for account lock' }
        $revoke = $sql.CreateCommand(); $revoke.CommandText = 'UPDATE AuthSessions SET RevokedAt=SYSDATETIMEOFFSET() WHERE RevokedAt IS NULL; COMMIT TRANSACTION;'
        [void]$revoke.ExecuteNonQuery()
        if (!$pending.Wait(15000)) { throw 'Password request did not complete' }
        if ([int]$pending.Result.StatusCode -ne 401) { throw "Revoked session changed password or received unexpected status $([int]$pending.Result.StatusCode)" }
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable fresh
        # A user-creation request also authenticates before it acquires the
        # account lock. Revoke its owner session while it is waiting there.
        $freshCookie = $fresh.Cookies.GetCookies([uri]$base)['ellam_access'].Value
        [void]$lock.ExecuteNonQuery()
        $createRequest = [System.Net.Http.HttpRequestMessage]::new([System.Net.Http.HttpMethod]::Post, "$base/api/v1/users")
        $createRequest.Headers.Add('Cookie', "ellam_access=$freshCookie")
        $createRequest.Headers.Add('Origin', 'http://localhost:3000')
        $createBody = @{ username = 'should-not-exist'; password = $newPassword; role = 'Analyst' } | ConvertTo-Json -Compress
        $createRequest.Content = [System.Net.Http.StringContent]::new($createBody, [Text.Encoding]::UTF8, 'application/json')
        $createPending = $client.SendAsync($createRequest)
        $blocked = $false
        for ($i = 0; $i -lt 100; $i++) {
            if ($createPending.IsCompleted) { throw 'User creation completed before the lock race was established.' }
            if ([int]$wait.ExecuteScalar() -gt 0) { $blocked = $true; break }
            Start-Sleep -Milliseconds 100
        }
        if (!$blocked) { throw 'Did not observe user creation waiting for account lock.' }
        [void]$revoke.ExecuteNonQuery()
        if (!$createPending.Wait(15000) -or [int]$createPending.Result.StatusCode -ne 403) { throw 'Revoked owner session was permitted to create a user.' }
        $countUsers = $sql.CreateCommand(); $countUsers.CommandText = "SELECT COUNT(*) FROM AspNetUsers WHERE UserName = 'should-not-exist'"
        if ([int]$countUsers.ExecuteScalar() -ne 0) { throw 'User was created by a revoked session.' }
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable fresh
        $anonymousLogout = Invoke-WebRequest "$base/api/v1/auth/logout" -Method Post -Headers $headers -UseBasicParsing
        if ($anonymousLogout.StatusCode -ne 204) { throw 'Anonymous logout did not return 204' }
        $validLogout = Invoke-WebRequest "$base/api/v1/auth/logout" -Method Post -Headers $headers -WebSession $fresh -UseBasicParsing
        if ($validLogout.StatusCode -ne 204) { throw 'Authenticated logout did not return 204' }
        try { Invoke-WebRequest "$base/api/v1/auth/me" -WebSession $fresh -UseBasicParsing | Out-Null; throw 'Logged out session was accepted' }
        catch { if (!$_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 401) { throw } }
        Write-Output 'Account race checks passed: revoked sessions cannot change passwords or create users; authenticated and anonymous logout work.'
    } finally { Pop-Location }
} finally {
    if ($sql) { $sql.Dispose() }
    if ($client) { $client.Dispose() }
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
    if ($database -notmatch '^EllamPasswordRace_[a-f0-9]{32}$') { throw 'Unexpected test database name' }
    $master = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
    try { $master.Open(); $command = $master.CreateCommand(); $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"; [void]$command.ExecuteNonQuery() } finally { $master.Dispose() }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @("$prefix.out", "$prefix.err")) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
}
