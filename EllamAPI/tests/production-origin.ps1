$ErrorActionPreference = 'Stop'
$api = Join-Path (Split-Path -Parent $PSScriptRoot) 'EllamAPI'
$framework = ([xml](Get-Content -Raw (Join-Path $api 'EllamAPI.csproj'))).Project.PropertyGroup.TargetFramework
$names = @('ForwardedHeaders__KnownProxies__0','AiSettings__Directory','ASPNETCORE_ENVIRONMENT', 'ConnectionStrings__Ellam', 'Jwt__Key', 'Frontend__Origin')
$previous = @{}
foreach ($name in $names) { $previous[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$outFile = Join-Path $env:TEMP ("ellam-origin-" + [guid]::NewGuid().ToString('N') + ".log")
$errFile = "$outFile.err"
$process = $null
function Stop-OriginTestProcess([System.Diagnostics.Process]$Target) {
    if (!$Target) { return }
    if (!$Target.HasExited) { Stop-Process -Id $Target.Id -Force }
    $null = $Target.WaitForExit(5000)
    $Target.Dispose()
}
try {
    $env:ForwardedHeaders__KnownProxies__0='127.0.0.1'
    $env:AiSettings__Directory=Join-Path $env:TEMP ('EllamTestSecrets_'+[guid]::NewGuid().ToString('N'))
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ConnectionStrings__Ellam = 'Server=127.0.0.1,1;Connect Timeout=1;Database=EllamOriginTest;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=False'
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    foreach ($origin in @('', 'http://example.com', 'https://example.com/path')) {
        $env:Frontend__Origin = $origin
        $process = Start-Process dotnet -ArgumentList @("bin\Debug\$framework\EllamAPI.dll",'--urls','http://127.0.0.1:5111') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $outFile -RedirectStandardError $errFile
        $rejected = $false
        for ($attempt = 0; $attempt -lt 60; $attempt++) {
            if ((Test-Path -LiteralPath $errFile) -and (Get-Content -Raw -LiteralPath $errFile) -match 'Frontend:Origin') { $rejected = $true; break }
            if ($process.HasExited) { break }
            Start-Sleep -Milliseconds 250
        }
        if (!$rejected) { throw 'Invalid origin did not trigger the expected startup validation.' }
        Stop-OriginTestProcess $process
        $process = $null
    }
    $env:Frontend__Origin = 'https://example.com'
    foreach ($connection in @(
        'Server=127.0.0.1,1;Connect Timeout=1;Database=EllamOriginTest;Trusted_Connection=True;Encrypt=False;TrustServerCertificate=False',
        'Server=127.0.0.1,1;Connect Timeout=1;Database=EllamOriginTest;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=True'
    )) {
        $env:ConnectionStrings__Ellam = $connection
        $process = Start-Process dotnet -ArgumentList @("bin\Debug\$framework\EllamAPI.dll",'--urls','http://127.0.0.1:5111') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $outFile -RedirectStandardError $errFile
        $rejected = $false
        for ($attempt = 0; $attempt -lt 60; $attempt++) {
            if ((Test-Path -LiteralPath $errFile) -and (Get-Content -Raw -LiteralPath $errFile) -match 'Encrypt=True and TrustServerCertificate=False') { $rejected = $true; break }
            if ($process.HasExited) { break }
            Start-Sleep -Milliseconds 250
        }
        if (!$rejected) { throw 'Insecure production SQL connection did not trigger the expected startup validation.' }
        Stop-OriginTestProcess $process
        $process = $null
    }
    $env:ConnectionStrings__Ellam = 'Server=127.0.0.1,1;Connect Timeout=1;Database=EllamOriginTest;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=False'
    $env:Frontend__Origin = 'https://example.com'
    $process = Start-Process dotnet -ArgumentList @("bin\Debug\$framework\EllamAPI.dll",'--urls','http://127.0.0.1:5111') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $outFile -RedirectStandardError $errFile
    $started = $false
    $proxyHeaders = @{'X-Forwarded-Proto'='https'; 'X-Forwarded-For'='192.0.2.10'}
    for ($attempt = 0; $attempt -lt 40; $attempt++) {
        if ($process.HasExited) { throw 'API rejected a valid HTTPS origin.' }
        try { if ((Invoke-WebRequest 'http://127.0.0.1:5111/health/live' -Headers $proxyHeaders -UseBasicParsing -TimeoutSec 1).StatusCode -eq 200) { $started = $true; break } } catch { Start-Sleep -Milliseconds 250 }
    }
    if (!$started) { throw 'API did not start with a valid origin.' }
    $blocked = $false
    try { $null = Invoke-WebRequest 'http://127.0.0.1:5111/health/live' -UseBasicParsing }
    catch { $blocked = [int]$_.Exception.Response.StatusCode -eq 400 }
    if (!$blocked) {throw 'Unproxied HTTP was accepted'}
    $asymmetricBlocked = $false
    try { $null = Invoke-WebRequest 'http://127.0.0.1:5111/health/live' -Headers @{'X-Forwarded-Proto'='https'} -UseBasicParsing }
    catch { $asymmetricBlocked = [int]$_.Exception.Response.StatusCode -eq 400 }
    if (!$asymmetricBlocked) {throw 'Proxy protocol without client IP was accepted'}
    Stop-OriginTestProcess $process
    $process = $null
    Write-Output 'Production origin, proxy and SQL TLS startup checks passed.'
} finally {
    if ($process) { Stop-OriginTestProcess $process }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $previous[$name], 'Process') }
    foreach ($path in @($outFile, $errFile)) {
        for ($attempt = 0; $attempt -lt 10 -and (Test-Path -LiteralPath $path); $attempt++) {
            try { Remove-Item -LiteralPath $path -ErrorAction Stop }
            catch [System.IO.IOException] { if ($attempt -eq 9) { throw }; Start-Sleep -Milliseconds 200 }
        }
    }
}
