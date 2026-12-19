param([switch]$LocalDB)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$database = 'EllamSalesTest_' + [guid]::NewGuid().ToString('N')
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
function Change-Status($session, [hashtable]$headers, [string]$base, $product, [string]$action) {
    $body = @{ action = $action; expectedUpdatedAt = $product.updatedAt } | ConvertTo-Json -Compress
    Invoke-RestMethod "$base/api/v1/products/$($product.id)/status" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $body
}
try {
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$database;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'product-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet bin\Debug\net10.0\EllamAPI.dll --initialize
        if ($LASTEXITCODE -ne 0) { throw 'Test initialization failed' }
        $process = Start-Process dotnet -ArgumentList @('bin\Debug\net10.0\EllamAPI.dll','--urls','http://127.0.0.1:5239') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
        $base = 'http://127.0.0.1:5239'
        $ready = $false
        for ($i = 0; $i -lt 80; $i++) { try { if ((Invoke-WebRequest "$base/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API did not start' }
        $headers = @{ Origin = 'http://localhost:3000' }
        $ownerLogin = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $ownerLogin -SessionVariable owner
        function Invoke-SalesCheck($path, $values = $null, $verb = 'Post') {
            $uri = "$base/api/v1/$path"
            if (!$values) { return Invoke-RestMethod $uri -Headers $headers -WebSession $owner }
            Invoke-RestMethod $uri -Method $verb -Headers $headers -WebSession $owner -ContentType 'application/json' -Body ($values | ConvertTo-Json -Compress)
        }
        $product = Invoke-SalesCheck 'products/' @{ name = 'Sales product'; kind = 'Service'; description = 'Sales test'; pricingRule = 'Fixed'; priceAmount = 1000; priceModel = 'Fixed'; priceUnit = 'item'; currencyCode = 'IRR'; minimumOrderQuantity = 1 }
        $product = Change-Status $owner $headers $base $product 'submit'
        $product = Change-Status $owner $headers $base $product 'publish'
        $org = Invoke-SalesCheck 'organizations/' @{ name='Sales org'; category='Test'; city='Test'; businessPhone=''; sourceUrl='' }
        $contact = Invoke-SalesCheck 'contacts/' @{ organizationId=$org.id; name='Test contact'; businessPhone=''; position='buyer' }
        $costs = Invoke-SalesCheck 'reports/costs'
        if ($costs.campaigns -ne 0 -or $costs.plannedBudgetTotal -ne 0) { throw 'Empty cost report failed' }
        $initial = Invoke-SalesCheck "contacts/$($contact.id)/changes?page=1"
        if ($initial.total -ne 5 -or $initial.items[0].actor -ne $env:Bootstrap__Username) { throw 'Contact creation history missing' }
        $null = Invoke-SalesCheck "contacts/$($contact.id)" @{ organizationId=$org.id; name='Test contact'; businessPhone=''; position='director' } Put
        $changes = Invoke-SalesCheck "contacts/$($contact.id)/changes?page=1"
        if ($changes.total -ne 6 -or $changes.items[0].newValue -ne 'director') { throw 'Contact change history mismatch' }
        $channels = Invoke-SalesCheck "workspace-views/organizations/$($org.id)/channels?purpose=sales&page=1"
        if ($channels.total -ne 1 -or $channels.items[0].sms -ne 'NoConsent') { throw 'Unexpected permission' }
        $row = Invoke-SalesCheck 'opportunities/' @{ title='Sales file'; organizationId=$org.id; productId=$product.id; evidence='Test' }
        $path = "opportunities/$($row.id)"
        $agents = Invoke-SalesCheck "$path/choices?kind=agents&page=1"
        if ($agents.items[0].name -ne $env:Bootstrap__Username) { throw 'Sales agent missing' }
        $row = Invoke-SalesCheck "$path/link" @{ revision=$row.revision; contactId=$contact.id; assignedTo=$env:Bootstrap__Username } Put
        Expect-Status 409 { Invoke-SalesCheck "contacts/$($contact.id)" @{ name='Test contact'; organizationId=$null } Put }
        Expect-Status 409 { Invoke-RestMethod "$base/api/v1/contacts/$($contact.id)" -Method Delete -Headers $headers -WebSession $owner }
        $check = Invoke-SalesCheck "contacts/$($contact.id)"
        if ($check.organizationId -ne $org.id) { throw 'Sales link was not preserved' }
        foreach ($stage in @('Qualified','Proposal')) {
            $row = Invoke-SalesCheck "$path/stage" @{ revision=$row.revision; stage=$stage }
        }
        $quote = @{ revision=$row.revision; quantity=1.125; validUntil=[datetime]::UtcNow.AddDays(1).ToString('yyyy-MM-dd'); terms='fixture' }
        $row = Invoke-SalesCheck "$path/quotes" $quote
        Expect-Status 409 { Invoke-SalesCheck "$path/quotes" $quote }
        $quote.revision = $row.revision
        $quote.quantity = 2
        $row = Invoke-SalesCheck "$path/quotes" $quote
        $row = Invoke-SalesCheck "$path/stage" @{ revision=$row.revision; stage='Negotiation' }
        Expect-Status 400 { Invoke-SalesCheck "$path/contracts" @{ revision=$row.revision; versionNo=1; contractNumber='TEST' } }
        $row = Invoke-SalesCheck "$path/contracts" @{ revision=$row.revision; versionNo=2; contractNumber='TEST' }
        $file = Invoke-SalesCheck "$path/file?page=1"
        if ($file.row.stage -ne 'Won' -or $file.contract -ne 'TEST' -or $file.total -ne 8 -or !$file.events[0].actorId -or $file.quotes[1].quantity -ne 1.125 -or $file.quotes[1].total -ne 1125 -or $file.quotes[0].total -ne 2000) { throw 'Contract or quote history mismatch' }
        $pipeline = Invoke-SalesCheck 'opportunities/pipeline?mode=deals&page=1&stage=Won'
        if ($pipeline.counts[0].total -ne 1 -or $pipeline.items[0].row.id -ne $row.id) { throw 'Pipeline mismatch' }
        Write-Output 'Sales workflow passed: assignment, transitions, quote history, stale writes, contract, audit and pipeline.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    if ($process) { $process.WaitForExit(5000); $process.Dispose() }
    if ($database -notmatch '^EllamSalesTest_[a-f0-9]{32}$') { throw 'Unexpected test database name' }
    $connection = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
