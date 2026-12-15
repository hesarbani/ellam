$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$database = 'EllamSegmentTest_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($database + '.log')
$err = Join-Path $env:TEMP ($database + '.err')
$process = $null
$names = @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
function Expect-Status([int]$expected, [scriptblock]$action) {
    try { & $action | Out-Null } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq $expected) { return }; throw }
    throw "Expected HTTP $expected"
}
try {
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$database;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'; $env:Bootstrap__Username = 'segment-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'; $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet run --no-build --no-launch-profile -- --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Test database initialization failed.' }
        Write-Output 'Temporary test database initialized.'
        $process = Start-Process dotnet -ArgumentList @('bin\Debug\net9.0\EllamAPI.dll','--urls','http://127.0.0.1:5116') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
        $base = 'http://127.0.0.1:5116'; $ready = $false
        for ($i=0; $i -lt 80; $i++) { try { if ((Invoke-WebRequest "$base/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready=$true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API did not start.' }
        Write-Output 'Temporary API is ready.'
        $headers = @{ Origin = 'http://localhost:3000' }
        $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable owner
        Write-Output 'Owner login passed.'
        $invalid = @{ name = ' '; description = ''; productId = $null; categoryId = $null; province = ''; city = ''; partyType = ''; revision = $null } | ConvertTo-Json -Compress
        Expect-Status 400 { Invoke-WebRequest "$base/api/v1/customer-segments/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $invalid -UseBasicParsing }
        $geography = Invoke-RestMethod "$base/api/v1/settings/geography" -Headers $headers -WebSession $owner
        if (@($geography | Where-Object { !$_.city }).Count -ne 31 -or @($geography | Where-Object { $_.province -eq 'تهران' -and $_.city -eq 'تهران' }).Count -ne 1) { throw 'Seeded Iranian provinces and provincial city autocomplete options are incomplete.' }
        $tehranProvinceOption = @($geography | Where-Object { $_.province -eq 'تهران' -and [string]::IsNullOrWhiteSpace($_.city) }) | Select-Object -First 1
        if (!$tehranProvinceOption) { throw "Exact Tehran province option missing; values: $(@($geography | Where-Object { $_.province -like '*تهران*' } | ConvertTo-Json -Compress))" }
        $options = Invoke-RestMethod "$base/api/v1/customer-segments/options" -Headers $headers -WebSession $owner
        if (@($options | Where-Object { $_.province -eq 'تهران' -and $_.city -eq 'تهران' }).Count -ne 1) { throw 'Segment geography autocomplete options did not return the configured city.' }
        Write-Output 'Geography autocomplete options passed.'
        $categoryOne = Invoke-RestMethod "$base/api/v1/business-categories/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body (@{ name = 'Segment category one'; parentId = $null } | ConvertTo-Json -Compress)
        $categoryTwo = Invoke-RestMethod "$base/api/v1/business-categories/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body (@{ name = 'Segment category two'; parentId = $null } | ConvertTo-Json -Compress)
        Write-Output 'Test categories created.'
        $input = @{ name = 'Tehran retail'; description = 'Retail stores in Tehran'; productId = $null; categoryId = $null; categoryIds = @($categoryOne.id, $categoryTwo.id); province = ''; city = ''; provinces = @('تهران'); cities = @('تهران'); partyType = ''; revision = $null } | ConvertTo-Json -Compress
        try { $segment = Invoke-RestMethod "$base/api/v1/customer-segments/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json; charset=utf-8' -Body ([System.Text.Encoding]::UTF8.GetBytes($input)) }
        catch { $reader = [System.IO.StreamReader]::new($_.Exception.Response.GetResponseStream()); $body = $reader.ReadToEnd(); $reader.Dispose(); throw "Creating multi-filter segment failed: $body; category ids: $($categoryOne.id), $($categoryTwo.id); request: $input" }
        if ($segment.status -ne 'Active' -or $segment.revision -ne 1) { throw 'Segment was not initialized as active revision 1.' }
        $list = Invoke-RestMethod "$base/api/v1/customer-segments/?page=1&pageSize=10" -Headers $headers -WebSession $owner
        if ($list.total -ne 1 -or $list.items[0].id -ne $segment.id -or $list.items[0].categoryIds.Count -ne 2 -or $list.items[0].provinces[0] -ne 'تهران' -or $list.items[0].cities[0] -ne 'تهران') { throw 'Segment list did not return persisted multi-category and multi-location filters.' }
        $organizations = Invoke-RestMethod "$base/api/v1/customer-segments/$($segment.id)/organizations?page=1&pageSize=5" -Headers $headers -WebSession $owner
        $expected = Invoke-RestMethod "$base/api/v1/lists/organizations?page=1&pageSize=100&province=$([uri]::EscapeDataString('تهران'))&city=$([uri]::EscapeDataString('تهران'))" -Headers $headers -WebSession $owner
        if ($organizations.total -ne $expected.total) { throw 'Segment matching did not apply geography criteria.' }
        $update = @{ name = 'Tehran retail updated'; description = 'Updated'; productId = $null; categoryId = $null; categoryIds = @($categoryOne.id, $categoryTwo.id); province = ''; city = ''; provinces = @('تهران'); cities = @('تهران'); partyType = ''; revision = 1 } | ConvertTo-Json -Compress
        $segment = Invoke-RestMethod "$base/api/v1/customer-segments/$($segment.id)" -Method Put -Headers $headers -WebSession $owner -ContentType 'application/json; charset=utf-8' -Body ([System.Text.Encoding]::UTF8.GetBytes($update))
        if ($segment.revision -ne 2) { throw 'Segment update did not advance revision.' }
        Expect-Status 409 { Invoke-WebRequest "$base/api/v1/customer-segments/$($segment.id)/archive?revision=1" -Method Post -Headers $headers -WebSession $owner -UseBasicParsing }
        $null = Invoke-RestMethod "$base/api/v1/customer-segments/$($segment.id)/archive?revision=2" -Method Post -Headers $headers -WebSession $owner
        $badStudy = @{ title = 'Bad evidence'; question = 'Question'; findings = 'Finding'; evidenceUrls = @('http://example.test/evidence'); revision = $null } | ConvertTo-Json -Compress
        Expect-Status 400 { Invoke-WebRequest "$base/api/v1/market-studies/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $badStudy -UseBasicParsing }
        $studyInput = @{ title = 'Tehran retail'; question = 'Which areas have target retailers?'; findings = 'Record verified observations here.'; evidenceUrls = @('https://example.test/report'); revision = $null } | ConvertTo-Json -Compress
        $study = Invoke-RestMethod "$base/api/v1/market-studies/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $studyInput
        if ($study.status -ne 'Draft' -or $study.evidenceUrls.Count -ne 1) { throw 'Market study draft or evidence did not persist.' }
        $study = Invoke-RestMethod "$base/api/v1/market-studies/$($study.id)/review?revision=1" -Method Post -Headers $headers -WebSession $owner
        Expect-Status 409 { Invoke-WebRequest "$base/api/v1/market-studies/$($study.id)/review?revision=1" -Method Post -Headers $headers -WebSession $owner -UseBasicParsing }
        $reviewedStudy = Invoke-RestMethod "$base/api/v1/market-studies/$($study.id)" -Headers $headers -WebSession $owner
        if ($reviewedStudy.status -ne 'Reviewed' -or $reviewedStudy.id -ne $study.id -or $reviewedStudy.productId) { throw 'Reviewed study details endpoint returned inconsistent data.' }
        Write-Output 'Market/customer discovery checks passed: saved segments, filtered membership, optimistic revisions, archive and evidence-backed study review.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    $connection = [System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True')
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"; [void]$command.ExecuteNonQuery() } catch { Write-Warning "Could not remove temporary test database because SQL is unavailable: $($_.Exception.Message)" } finally { $connection.Dispose() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
}
