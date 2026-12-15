$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$database = 'EllamProductTest_' + [guid]::NewGuid().ToString('N')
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
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$database;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'product-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet run --no-build --no-launch-profile -- --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Test initialization failed' }
        $process = Start-Process dotnet -ArgumentList @('bin\Debug\net9.0\EllamAPI.dll','--urls','http://127.0.0.1:5115') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
        $base = 'http://127.0.0.1:5115'
        $ready = $false
        for ($i = 0; $i -lt 80; $i++) { try { if ((Invoke-WebRequest "$base/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API did not start' }
        $headers = @{ Origin = 'http://localhost:3000' }
        $ownerLogin = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $ownerLogin -SessionVariable owner
        $invalidPrice = @{ name = 'Invalid price'; kind = 'Service'; priceAmount = -1 } | ConvertTo-Json -Compress
        Expect-Status 400 { Invoke-WebRequest "$base/api/v1/products/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $invalidPrice -UseBasicParsing }
        $input = @{ name = 'Test service'; kind = 'Service'; description = 'Lifecycle test'; pricingRule = 'Quoted'; priceAmount = 459000; stockQuantity = 8; priceModel = 'Fixed'; priceUnit = 'کاربر در ماه'; currencyCode = 'IRT'; minimumOrderQuantity = 2 } | ConvertTo-Json -Compress
        $product = Invoke-RestMethod "$base/api/v1/products/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $input
        if ($product.status -ne 'Draft' -or $product.priceAmount -ne 459000 -or $product.stockQuantity -ne 8 -or $product.priceUnit -ne 'کاربر در ماه' -or $product.currencyCode -ne 'IRT') { throw 'New product fields or initial status were not persisted' }
        $quote = Invoke-RestMethod "$base/api/v1/products/$($product.id)/price-preview?quantity=3" -Headers $headers -WebSession $owner
        if (!$quote.isEligible -or $quote.total -ne 1377000 -or $quote.currencyCode -ne 'IRT') { throw 'Fixed price quote was not calculated correctly' }
        $belowMinimum = Invoke-RestMethod "$base/api/v1/products/$($product.id)/price-preview?quantity=1" -Headers $headers -WebSession $owner
        if ($belowMinimum.isEligible -or !$belowMinimum.reason) { throw 'Minimum order quantity was not enforced in quote preview' }
        $negotiated = @{ name = 'Negotiated service'; kind = 'Service'; priceModel = 'Negotiated'; priceUnit = 'پروژه'; currencyCode = 'IRT'; pricingRule = 'نیازمند بررسی' } | ConvertTo-Json -Compress
        $negotiatedProduct = Invoke-RestMethod "$base/api/v1/products/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $negotiated
        $negotiatedQuote = Invoke-RestMethod "$base/api/v1/products/$($negotiatedProduct.id)/price-preview?quantity=1" -Headers $headers -WebSession $owner
        if ($negotiatedQuote.isEligible -or $negotiatedQuote.total -ne $null -or !$negotiatedQuote.isNegotiable) { throw 'Negotiated pricing must not fabricate a numeric quote' }
        $product = Change-Status $owner $headers $base $product 'submit'
        if ($product.status -ne 'Review') { throw 'Submit must move product to Review' }
        $staleProduct = $product
        $product = Change-Status $owner $headers $base $product 'publish'
        if ($product.status -ne 'Active') { throw 'Publish must move product to Active' }
        Expect-Status 409 { Change-Status $owner $headers $base $staleProduct 'archive' }
        $product = Change-Status $owner $headers $base $product 'archive'
        if ($product.status -ne 'Archived') { throw 'Archive must move product to Archived' }
        $product = Change-Status $owner $headers $base $product 'restore'
        if ($product.status -ne 'Draft') { throw 'Restore must return product to Draft' }

        $user = @{ username = 'product-sales'; password = $env:Bootstrap__Password; role = 'Sales' } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/users" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $user
        $salesLogin = @{ username = 'product-sales'; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $salesLogin -SessionVariable sales
        Expect-Status 403 { Change-Status $sales $headers $base $product 'submit' }
        Write-Output 'Product lifecycle checks passed: draft, review, publish, archive, restore, stale version and role authorization.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    if ($process) { $process.WaitForExit(5000); $process.Dispose() }
    if ($database -notmatch '^EllamProductTest_[a-f0-9]{32}$') { throw 'Unexpected test database name' }
    $connection = [System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5')
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
