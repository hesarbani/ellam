param([switch]$LocalDB)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
$api = Join-Path (Split-Path -Parent $PSScriptRoot) 'EllamAPI'
$testDb = 'EllamConsentPreview_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($testDb + '.out.log')
$err = Join-Path $env:TEMP ($testDb + '.err.log')
$process = $null
$saved = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password')) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'preview-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    Push-Location $api
    try {
        & dotnet run --no-build --no-launch-profile -- --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Test database initialization failed.' }
        $process = Start-Process -FilePath 'dotnet' -ArgumentList @('bin\Debug\net10.0\EllamAPI.dll','--urls','http://127.0.0.1:5142') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
        $ready = $false
        for ($i = 0; $i -lt 80; $i++) { if ($process.HasExited) { throw 'Test API exited.' }; try { if ((Invoke-WebRequest 'http://127.0.0.1:5142/health' -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API did not start.' }
        $base = 'http://127.0.0.1:5142/api/v1'
        $headers = @{ Origin = 'http://localhost:3000' }
        $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable owner
        $org = @{ name = 'Preview test'; category = ''; city = ''; businessPhone = ''; sourceUrl = '' } | ConvertTo-Json -Compress
        $organization = Invoke-RestMethod "$base/organizations/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $org
        $payload = @{ organizationId = $organization.id; name = 'Preview test'; businessPhone = ''; position = ''; doNotContact = $false } | ConvertTo-Json -Compress
        $contact = Invoke-RestMethod "$base/contacts/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $payload
        $path = "$base/contacts/$($contact.id)/permissions/consent-preview"
        $url = $path + '?channel=Sms&purpose=marketing'
        function ExpectStatus($requestUrl, $webSession, [int]$expected) {
            try {
                $null = Invoke-WebRequest $requestUrl -WebSession $webSession -UseBasicParsing
                throw "Expected HTTP $expected."
            } catch {
                if (!$_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne $expected) { throw }
            }
        }
        ExpectStatus $url ([Microsoft.PowerShell.Commands.WebRequestSession]::new()) 401
        $preview = Invoke-RestMethod $url -Headers $headers -WebSession $owner
        if ($preview.result -ne 'NoConsent' -or !$preview.isPointInTime -or $preview.authorizesEnqueueOrDelivery -ne $false) { throw 'No-consent preview is invalid.' }
        ExpectStatus ("$base/contacts/$([guid]::NewGuid())/permissions/consent-preview?channel=Sms&purpose=marketing") $owner 404
        ExpectStatus ($path + '?channel=Sms&purpose=%20marketing') $owner 400
        ExpectStatus ($path + '?channel=99&purpose=marketing') $owner 400
        $permission = @{ channel = 'Sms'; purpose = 'marketing'; decision = 'Granted'; evidence = 'Test only' } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/contacts/$($contact.id)/permissions/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $permission
        $preview = Invoke-RestMethod $url -Headers $headers -WebSession $owner
        if ($preview.result -ne 'Allowed' -or $preview.authorizesEnqueueOrDelivery -ne $false) { throw 'Granted consent preview is invalid.' }
        $revocation = @{ channel = 'Sms'; purpose = 'marketing'; decision = 'Revoked'; evidence = 'Test only' } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/contacts/$($contact.id)/permissions/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $revocation
        if ((Invoke-RestMethod $url -Headers $headers -WebSession $owner).result -ne 'Revoked') { throw 'Revocation was not reflected.' }
        $suppression = @{ organizationId = $organization.id; name = 'Preview test'; businessPhone = ''; position = ''; doNotContact = $true } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/contacts/$($contact.id)" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $suppression
        if ((Invoke-RestMethod $url -Headers $headers -WebSession $owner).result -ne 'Suppressed') { throw 'Suppression was not reflected.' }
        $user = @{ username = 'preview-analyst'; password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'; role = 'Analyst' }
        $null = Invoke-RestMethod "$base/users/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body ($user | ConvertTo-Json -Compress)
        $null = Invoke-RestMethod "$base/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body (@{ username = $user.username; password = $user.password } | ConvertTo-Json -Compress) -SessionVariable analyst
        ExpectStatus $url $analyst 403
        $sales = @{ username = 'preview-sales'; password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'; role = 'Sales' }
        $null = Invoke-RestMethod "$base/users/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body ($sales | ConvertTo-Json -Compress)
        $null = Invoke-RestMethod "$base/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body (@{ username = $sales.username; password = $sales.password } | ConvertTo-Json -Compress) -SessionVariable salesperson
        ExpectStatus $url $salesperson 403
        Write-Output 'Consent preview HTTP checks passed.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force; $process.WaitForExit() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    if ($testDb -notmatch '^EllamConsentPreview_[a-f0-9]{32}$') { throw 'Unexpected database name; refusing cleanup.' }
    $connection = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Trusted_Connection=True;TrustServerCertificate=True")
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID('$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    Remove-Item -LiteralPath $log,$err -ErrorAction SilentlyContinue
}
