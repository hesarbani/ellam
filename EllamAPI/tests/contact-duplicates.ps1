$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$testDb = 'EllamDuplicates_' + [guid]::NewGuid().ToString('N')
$logPath = Join-Path $env:TEMP ($testDb + '.out.log')
$errPath = Join-Path $env:TEMP ($testDb + '.err.log')
$process = $null
$saved = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password')) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'duplicate-test-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    Push-Location $api
    try {
        & dotnet run --no-build --no-launch-profile -- --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Test database initialization failed.' }
        $process = Start-Process -FilePath 'dotnet' -ArgumentList @('bin\Debug\net10.0\EllamAPI.dll','--urls','http://127.0.0.1:5134') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $logPath -RedirectStandardError $errPath
        $ready = $false
        for ($i = 0; $i -lt 80; $i++) { if ($process.HasExited) { throw 'Test API exited before readiness.' }; try { if ((Invoke-WebRequest 'http://127.0.0.1:5134/health' -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { Start-Sleep -Milliseconds 250; if ($process.HasExited) { throw 'Test API exited before readiness.' }; $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API did not become ready.' }
        $headers = @{ Origin = 'http://localhost:3000' }
        $unauthorized = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5134/api/v1/lists/contacts-duplicate-phone?page=1&pageSize=20' -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 401) { $unauthorized = $true } }
        if (!$unauthorized) { throw 'Anonymous duplicate lookup must be rejected.' }
        $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod 'http://127.0.0.1:5134/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable session
        $org = @{ name = 'Duplicate test'; category = ''; city = ''; businessPhone = ''; sourceUrl = '' } | ConvertTo-Json -Compress
        $createdOrg = Invoke-RestMethod 'http://127.0.0.1:5134/api/v1/organizations/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $org
        $persianDigits = [string]::new([char]0x06F1, 7)
        foreach ($entry in @(@('First','123456789'),@('Second','123456789'),@('Third','987654321'),@('Fourth','987654321'),@('Single','4444444'),@('Empty1',''),@('Empty2',''),@('Invalid1','123-4567'),@('Invalid2','123-4567'),@('Persian1',$persianDigits),@('Persian2',$persianDigits))) {
            $payload = @{ organizationId = $createdOrg.id; name = $entry[0]; businessPhone = $entry[1]; position = ''; doNotContact = $false } | ConvertTo-Json -Compress
            $null = Invoke-RestMethod 'http://127.0.0.1:5134/api/v1/contacts/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $payload
        }
        $first = Invoke-RestMethod 'http://127.0.0.1:5134/api/v1/lists/contacts-duplicate-phone?page=1&pageSize=3' -Headers $headers -WebSession $session
        $second = Invoke-RestMethod 'http://127.0.0.1:5134/api/v1/lists/contacts-duplicate-phone?page=2&pageSize=3' -Headers $headers -WebSession $session
        if ($first.total -ne 4 -or @($first.items).Count -ne 3 -or @($second.items).Count -ne 1) { throw 'Duplicate count or pagination is incorrect.' }
        $names = @($first.items + $second.items | ForEach-Object { $_.name })
        if (@($names | Sort-Object -Unique).Count -ne 4 -or @($names | Where-Object { $_ -in @('Empty1','Empty2','Invalid1','Invalid2') }).Count -ne 0) { throw 'Invalid numbers were included or pages overlap.' }
        $search = Invoke-RestMethod 'http://127.0.0.1:5134/api/v1/lists/contacts-duplicate-phone?page=1&pageSize=20&search=First' -Headers $headers -WebSession $session
        if ($search.total -ne 1 -or $search.items[0].name -ne 'First') { throw 'Search must filter results after duplicate detection.' }
        Write-Output 'Contact duplicate checks passed.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    $connection = [System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True')
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID('$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    Remove-Item -LiteralPath $logPath,$errPath -ErrorAction SilentlyContinue
}
