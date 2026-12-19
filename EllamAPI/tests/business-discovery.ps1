$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$testDb = 'EllamDiscoveryTest_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($testDb + '.out.log')
$err = Join-Path $env:TEMP ($testDb + '.err.log')
$process = $null
$saved = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default')) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'fixture-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet run --no-build --no-launch-profile -- --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Database initialization failed.' }
        $process = Start-Process dotnet -ArgumentList @('bin\Debug\net10.0\EllamAPI.dll','--urls','http://127.0.0.1:5172') -WorkingDirectory $api -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError $err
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
        $parent=PostJson "$base/business-categories/" @{name='Fixture parent';parentId=$null}
        $child=PostJson "$base/business-categories/" @{name='Fixture child';parentId=$parent.id}
        $tree=Invoke-RestMethod "$base/business-categories/tree" -Headers $headers -WebSession $session
        if (@($tree).Count -ne 1 -or $tree[0].children[0].id -ne $child.id) { throw 'Category hierarchy is incorrect.' }
        ExpectCode { PostJson "$base/business-categories/" @{name='Fixture child';parentId=$parent.id} } 409
        ExpectCode { Invoke-RestMethod "$base/business-categories/$($parent.id)" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body (@{name='Fixture parent';parentId=$child.id} | ConvertTo-Json -Compress) } 400
        ExpectCode { Invoke-RestMethod "$base/business-categories/$($parent.id)" -Method Delete -Headers $headers -WebSession $session } 409
        $source=PostJson "$base/sources/" @{name='Fixture source';baseUrl='https://example.com/';notes='Synthetic source'}
        $approved=PostJson "$base/sources/$($source.id)/approve-access" @{revision=$source.revision;evidence='Synthetic fixture';termsReviewed=$true}
        $input=@{url='https://example.com/fixture#map';name='Fixture business';city='Test';phone='02112345678';categoryId=$child.id;partyType='Legal';website='https://example.com/';email='fixture@example.com';address='Test address';latitude=35.6;longitude=51.4;imageUrl='https://example.com/image.png';description='Fixture'}
        ExpectCode { Invoke-RestMethod "$base/business-categories/" -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body (@{name='Unauthorized';parentId=$null} | ConvertTo-Json -Compress) } 403
        ExpectCode { Invoke-RestMethod "$base/sources/$($source.id)/discoveries" -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body ($input | ConvertTo-Json -Compress) } 403
        $first=PostJson "$base/sources/$($source.id)/discoveries" $input
        if (!$first.created -or $first.organization.sourceUrl -ne 'https://example.com/fixture' -or $first.organization.categoryId -ne $child.id) { throw 'Discovery creation or provenance failed.' }
        $input.name='Changed fixture';$second=PostJson "$base/sources/$($source.id)/discoveries" $input
        if ($second.created -or $second.organization.id -ne $first.organization.id -or $second.organization.name -ne 'Fixture business') { throw 'Duplicate prevention failed.' }
        $list=Invoke-RestMethod "$base/lists/organizations?page=1&pageSize=20&search=Fixture" -Headers $headers -WebSession $session
        $org=$list.items | Where-Object { $_.id -eq $first.organization.id } | Select-Object -First 1
        if (!$org -or $org.categoryName -ne 'Fixture child' -or $org.partyType -ne 'Legal' -or $org.address -ne 'Test address' -or $org.latitude -ne 35.6 -or $org.longitude -ne 51.4 -or $org.email -ne 'fixture@example.com') { throw 'Organization profile or category was not persisted.' }
        ExpectCode { Invoke-RestMethod "$base/business-categories/$($child.id)" -Method Delete -Headers $headers -WebSession $session } 409
        $input.url='https://other.example/fixture'; ExpectCode { PostJson "$base/sources/$($source.id)/discoveries" $input } 400
        Write-Output 'Business category and discovery persistence checks passed.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    $connection=[System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True')
    try { $connection.Open(); $command=$connection.CreateCommand(); $command.CommandText="IF DB_ID(N'$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
}
