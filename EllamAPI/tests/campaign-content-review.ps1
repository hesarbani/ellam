$ErrorActionPreference = 'Stop'
$api = Join-Path (Split-Path -Parent $PSScriptRoot) 'EllamAPI'
$testDb = 'EllamContentReview_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($testDb + '.out.log')
$err = Join-Path $env:TEMP ($testDb + '.err.log')
$saved = @{}
$names = @('ConnectionStrings__Ellam', 'Jwt__Key', 'ASPNETCORE_ENVIRONMENT', 'Bootstrap__Username', 'Bootstrap__Password', 'Logging__LogLevel__Default')
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
$process = $null
try {
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'content-review-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try { & dotnet run --no-build --no-launch-profile -- --initialize *> $null; if ($LASTEXITCODE -ne 0) { throw 'Initialization failed.' } } finally { Pop-Location }
    $process = Start-Process -FilePath 'dotnet' -ArgumentList @('bin\Debug\net9.0\EllamAPI.dll','--urls','http://127.0.0.1:5119') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
    $ready = $false
    for ($i = 0; $i -lt 40; $i++) { try { if ((Invoke-WebRequest 'http://127.0.0.1:5119/health' -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
    if (!$ready) { throw 'Test API did not become ready.' }
    $headers = @{ Origin = 'http://localhost:3000' }
    $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
    $null = Invoke-RestMethod 'http://127.0.0.1:5119/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable session
    $body = @{ name='Content review'; product='Product'; audience='Audience'; goal='Inquiry'; channel='Manual'; budget=100; startsOn='2026-11-28'; endsOn='2026-12-01' } | ConvertTo-Json -Compress
    $campaign = Invoke-RestMethod 'http://127.0.0.1:5119/api/v1/campaigns/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $body
    $url = "http://127.0.0.1:5119/api/v1/campaigns/$($campaign.id)"
    $draft = @{ revision=$campaign.revision } | ConvertTo-Json -Compress
    $submitted = Invoke-RestMethod ($url + '/submit-review') -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $draft
    $reviewRevision = @{ revision=$submitted.revision } | ConvertTo-Json -Compress
    $before = Invoke-RestMethod ($url + '/reviews?page=1&pageSize=10') -Headers $headers -WebSession $session
    if ($before.items[0].contentReviewAcknowledged) { throw 'Unreviewed content was shown as acknowledged.' }
    $analyst = @{ username='content-review-analyst'; password=$env:Bootstrap__Password; role='Analyst' } | ConvertTo-Json -Compress
    $null = Invoke-RestMethod 'http://127.0.0.1:5119/api/v1/users' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $analyst
    $analystLogin = @{ username='content-review-analyst'; password=$env:Bootstrap__Password } | ConvertTo-Json -Compress
    $null = Invoke-RestMethod 'http://127.0.0.1:5119/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $analystLogin -SessionVariable analystSession
    $forbidden = $false
    try { $null = Invoke-WebRequest ($url + '/acknowledge-content-review') -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body $reviewRevision -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $forbidden = $true } else { throw } }
    if (!$forbidden) { throw 'Analyst was allowed to acknowledge campaign content review.' }
    $result = Invoke-RestMethod ($url + '/acknowledge-content-review') -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $reviewRevision
    if ($result.status -ne 'Review' -or $result.revision -ne ($submitted.revision + 1)) { throw 'Content review changed status or failed to advance revision.' }
    $after = Invoke-RestMethod ($url + '/reviews?page=1&pageSize=10') -Headers $headers -WebSession $session
    if (!$after.items[0].contentReviewAcknowledged -or $after.items[0].snapshot.name -ne 'Content review') { throw 'Review history did not show the acknowledged snapshot.' }
    foreach ($version in @($submitted.revision, $result.revision)) {
        $conflict = $false
        try { $null = Invoke-WebRequest ($url + '/acknowledge-content-review') -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body (@{revision=$version} | ConvertTo-Json -Compress) -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $conflict = $true } else { throw } }
        if (!$conflict) { throw 'A stale or repeated content review was accepted.' }
    }
    $connection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
    try {
        $connection.Open(); $cmd = $connection.CreateCommand()
        $cmd.CommandText = "SELECT COUNT(*) FROM CampaignEvents WHERE CampaignId = @id AND Action = N'ContentReviewAcknowledged' AND Revision = @revision AND SnapshotJson IS NOT NULL"
        [void]$cmd.Parameters.AddWithValue('@id', [guid]$campaign.id); [void]$cmd.Parameters.AddWithValue('@revision', [int]$result.revision)
        if ($cmd.ExecuteScalar() -ne 1) { throw 'Content review event missing or duplicated.' }
        $cmd.CommandText = 'SELECT COUNT(*) FROM QueuedJobs'; $cmd.Parameters.Clear()
        if ($cmd.ExecuteScalar() -ne 0) { throw 'Content review unexpectedly enqueued a job.' }
    } finally { $connection.Dispose() }
    $returned = Invoke-RestMethod ($url + '/return-draft') -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body (@{revision=$result.revision} | ConvertTo-Json -Compress)
    if ($returned.status -ne 'Draft') { throw 'Reviewed campaign could not be returned to draft.' }
    Write-Output 'Campaign content review checks passed.'
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    if ($testDb -notmatch '^EllamContentReview_[a-f0-9]{32}$') { throw 'Unexpected database name.' }
    $connection = [System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5')
    try { $connection.Open(); $cmd = $connection.CreateCommand(); $cmd.CommandText = "IF DB_ID(N'$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; $cmd.CommandTimeout = 30; [void]$cmd.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($path in @($log, $err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
