$ErrorActionPreference = 'Stop'
$api = Join-Path (Split-Path -Parent $PSScriptRoot) 'EllamAPI'
$names = @('ForwardedHeaders__KnownProxies__0','AiSettings__Directory','ASPNETCORE_ENVIRONMENT', 'ConnectionStrings__Ellam', 'Jwt__Key', 'Frontend__Origin')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$prefix = Join-Path $env:TEMP ('ellam-size-' + [guid]::NewGuid().ToString('N'))
$bodyFile = "$prefix.json"
$outFile = "$prefix.log"
$errFile = "$prefix.err"
$process = $null
try {
    $env:ForwardedHeaders__KnownProxies__0='127.0.0.1'
    $env:AiSettings__Directory=$env:TEMP
    $proxy=@{'X-Forwarded-For'='192.0.2.23';'X-Forwarded-Proto'='https'; Origin='https://example.test'}
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ConnectionStrings__Ellam = 'Server=127.0.0.1,1;Connect Timeout=1;Database=EllamSizeTest;Trusted_Connection=True;Encrypt=True;TrustServerCertificate=False'
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:Frontend__Origin = 'https://example.test'
    $process = Start-Process dotnet -ArgumentList @('bin\Release\net10.0\EllamAPI.dll','--urls','http://127.0.0.1:5117') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $outFile -RedirectStandardError $errFile
    $started = $false
    for ($i = 0; $i -lt 80; $i++) {
        if ($process.HasExited) { throw 'API exited before starting' }
        try { if ((Invoke-WebRequest 'http://127.0.0.1:5117/health/live' -Headers $proxy -UseBasicParsing -TimeoutSec 1).StatusCode -eq 200) { $started = $true; break } } catch { Start-Sleep -Milliseconds 250 }
    }
    if (!$started) { throw 'API did not start' }
    $base = 'http://127.0.0.1:5117/api/v1/auth/login'
    $headers = $proxy
    try { Invoke-WebRequest $base -Method Post -Headers $headers -ContentType 'application/json' -Body '{"username":"","password":"x"}' -UseBasicParsing | Out-Null; throw 'Small invalid login was not rejected' }
    catch { if (!$_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 401) { throw } }
    [System.IO.File]::WriteAllText($bodyFile, ('{"username":"","password":"' + ('x' * (1024 * 1024 + 1)) + '"}'), [Text.UTF8Encoding]::new($false))
    foreach ($chunked in @($false, $true)) {
        $curlArgs = @('--silent','--show-error','--output','NUL','--write-out','%{http_code}','--request','POST','--header','Origin: https://example.test','--header','X-Forwarded-For: 192.0.2.23','--header','X-Forwarded-Proto: https','--header','Content-Type: application/json')
        if ($chunked) { $curlArgs += @('--header','Transfer-Encoding: chunked') }
        $curlArgs += @('--data-binary', "@$bodyFile", $base)
        $status = & curl.exe @curlArgs
        if ($LASTEXITCODE -ne 0 -or $status -ne '413') { throw "Oversized request was not rejected with 413 (chunked=$chunked, status=$status)" }
    }
    Write-Output 'Request-size checks passed: normal request, Content-Length and chunked oversized bodies.'
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @($bodyFile, $outFile, $errFile)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
}
