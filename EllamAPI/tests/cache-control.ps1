$ErrorActionPreference = 'Stop'
$api = Join-Path (Split-Path -Parent $PSScriptRoot) 'EllamAPI'
$names = @('ASPNETCORE_ENVIRONMENT','ConnectionStrings__Ellam','Jwt__Key','Frontend__Origin')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$prefix = Join-Path $env:TEMP ('ellam-cache-' + [guid]::NewGuid().ToString('N'))
$process = $null
try {
    $env:ASPNETCORE_ENVIRONMENT = 'Production'
    $env:ConnectionStrings__Ellam = 'Server=localhost;Database=EllamCacheTest;Trusted_Connection=True;TrustServerCertificate=True'
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:Frontend__Origin = 'https://example.test'
    $process = Start-Process dotnet -ArgumentList @('bin\Release\net9.0\EllamAPI.dll','--urls','http://127.0.0.1:5122') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput "$prefix.out" -RedirectStandardError "$prefix.err"
    $base = 'http://127.0.0.1:5122'
    $ready = $false
    for ($i = 0; $i -lt 80; $i++) {
        if ($process.HasExited) { throw 'API exited before starting' }
        try { if ((Invoke-WebRequest "$base/health/live" -UseBasicParsing -TimeoutSec 1).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 }
    }
    if (!$ready) { throw 'API did not start' }
    $logout = Invoke-WebRequest "$base/api/v1/auth/logout" -Method Post -Headers @{ Origin = 'https://example.test' } -UseBasicParsing
    if ($logout.StatusCode -ne 204 -or $logout.Headers['Cache-Control'] -ne 'no-store') { throw 'Successful API response did not have no-store' }
    foreach ($path in @('/api/v1/auth/me', '/api/no-such-route')) {
        try { Invoke-WebRequest "$base$path" -UseBasicParsing | Out-Null; throw 'Expected error response' }
        catch {
            if (!$_.Exception.Response -or $_.Exception.Response.Headers['Cache-Control'] -ne 'no-store') { throw 'API error response did not have no-store' }
        }
    }
    Write-Output 'Cache-control checks passed for successful, unauthorized and unknown API routes.'
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @("$prefix.out", "$prefix.err")) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
}
