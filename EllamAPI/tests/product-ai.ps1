param([switch]$LocalDB, [string]$ApiBuild)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$database = 'EllamKnowledgeTest_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($database + '.log')
$err = Join-Path $env:TEMP ($database + '.err')
$process = $null
$fixture = $null
$names = @('AiSettings__Directory','ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default')
$saved = @{}
foreach ($name in $names) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
function Expect-Status([int]$expected, [scriptblock]$action) {
    try { & $action | Out-Null } catch {
        if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq $expected) { return }
        throw
    }
    throw "Expected HTTP $expected"
}
try {
    $env:AiSettings__Directory = Join-Path $env:TEMP $database
    if (!$ApiBuild) { $ApiBuild = Join-Path $api 'bin/Debug/net10.0' }
    $dll = Join-Path $ApiBuild 'EllamAPI.dll'
    $fixture = Start-Process node -ArgumentList @('product-ai-fixture.cjs') -WindowStyle Hidden -WorkingDirectory $PSScriptRoot -PassThru
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$database;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'product-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet $dll --initialize
        if ($LASTEXITCODE -ne 0) { throw 'Test initialization failed' }
        $process = Start-Process dotnet -ArgumentList @(('"' + $dll + '"'),'--urls','http://127.0.0.1:15180') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $log -RedirectStandardError $err
        $base = 'http://127.0.0.1:15180'
        $ready = $false
        for ($i = 0; $i -lt 80; $i++) { try { if ((Invoke-WebRequest "$base/health" -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready -or $process.HasExited) { throw 'Test API did not start' }
        $headers = @{ Origin = 'http://localhost:3000' }
        $ownerLogin = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $ownerLogin -SessionVariable owner
        $input = @{ name = 'Test service'; kind = 'Service'; description = 'Lifecycle test'; pricingRule = 'Quoted'; priceAmount = 459000; stockQuantity = 8; priceModel = 'Fixed'; priceUnit = 'کاربر در ماه'; currencyCode = 'IRT'; minimumOrderQuantity = 2 } | ConvertTo-Json -Compress
        $product = Invoke-RestMethod "$base/api/v1/products/" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json; charset=utf-8' -Body ([System.Text.Encoding]::UTF8.GetBytes($input))
        $user = @{ username = 'product-sales'; password = $env:Bootstrap__Password; role = 'Sales' } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/users" -Method Post -Headers $headers -WebSession $owner -ContentType 'application/json' -Body $user
        $salesLogin = @{ username = 'product-sales'; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType 'application/json' -Body $salesLogin -SessionVariable sales
        if ($fixture.HasExited) { throw 'Fixture did not bind to port 15181.' }
        $settingsUrl = "$base/api/v1/settings/ai"
        $knowledge = "$base/api/v1/products/$($product.id)/knowledge"
        function Invoke-KnowledgeApi($url, $method='Get', $body=$null, $session=$owner) {
            $parameters = @{ Uri=$url; Method=$method; Headers=$headers; WebSession=$session; ContentType='application/json' }
            if ($body) { $parameters.Body = $body | ConvertTo-Json -Compress }
            Invoke-RestMethod @parameters
        }
        $null = Invoke-KnowledgeApi $settingsUrl Put @{ provider='Ollama'; model='fixture'; localIp='127.0.0.1'; localPort=15181 }
        $null = Invoke-KnowledgeApi "$settingsUrl/test" Post
        Expect-Status 403 { Invoke-KnowledgeApi "$knowledge/analyze" Post $null $sales }
        $result = Invoke-KnowledgeApi "$knowledge/analyze" Post
        $field = $result.fields | Where-Object key -eq 'features'
        if ($field.status -ne 'Suggested' -or $field.sourceDetail -ne 'Lifecycle test') { throw 'Invalid suggestion status' }
        Expect-Status 503 { Invoke-KnowledgeApi "$knowledge/analyze" Post }
        $result = Invoke-KnowledgeApi "$knowledge/questions/generate" Post
        $questions = @($result.fields | Where-Object key -like 'ai_*')
        if ($questions.Count -ne 3) { throw 'Expected three distinct product questions.' }
        Expect-Status 422 { Invoke-KnowledgeApi "$knowledge/questions/generate" Post }
        $saved = Invoke-KnowledgeApi "$knowledge/features" Put @{revision=$field.revision;value='verified'}
        if ($saved.status -ne 'Confirmed') { throw 'Answer confirmation missing' }
        Expect-Status 409 { Invoke-KnowledgeApi "$knowledge/features" Put @{revision=$field.revision;value='stale'} }
        $key = $questions[0].key
        $deleteUrl = "$knowledge/questions/$($key.Substring(3))"
        $saved = Invoke-KnowledgeApi "$knowledge/$key" Put @{revision=0;value='verified'}
        Expect-Status 403 { Invoke-KnowledgeApi "$($deleteUrl)?revision=$($saved.revision)" Delete $null $sales }
        Expect-Status 409 { Invoke-KnowledgeApi "$($deleteUrl)?revision=0" Delete }
        $null = Invoke-KnowledgeApi "$($deleteUrl)?revision=$($saved.revision)" Delete
        Expect-Status 409 { Invoke-KnowledgeApi "$knowledge/$key" Put @{revision=0;value='orphan'} }
        $null = Invoke-KnowledgeApi "$knowledge/questions/$($questions[1].key.Substring(3))?revision=0" Delete
        $remaining = Invoke-KnowledgeApi $knowledge
        if (@($remaining.fields | Where-Object key -like 'ai_*').Count -ne 1) { throw 'Delete did not persist.' }
        Add-Type -AssemblyName System.Net.Http
        $handler = [System.Net.Http.HttpClientHandler]::new()
        $handler.CookieContainer = $owner.Cookies
        $handler.UseProxy = $false
        $client = [System.Net.Http.HttpClient]::new($handler)
        try {
            $client.DefaultRequestHeaders.Add('Origin', $headers.Origin)
            $raceKey = $questions[2].key
            $body = [System.Net.Http.StringContent]::new('{"value":"concurrent","revision":0}',[System.Text.Encoding]::UTF8,'application/json')
            $answer = $client.PutAsync("$knowledge/$raceKey",$body)
            $delete = $client.DeleteAsync("$knowledge/questions/$($raceKey.Substring(3))?revision=0")
            $answerCode = [int]$answer.Result.StatusCode
            $deleteCode = [int]$delete.Result.StatusCode
            if (!(($answerCode -eq 200 -and $deleteCode -eq 409) -or ($answerCode -eq 409 -and $deleteCode -eq 204))) {
                throw "Unexpected concurrent answer/delete result: $answerCode, $deleteCode"
            }
        } finally { $client.Dispose() }
        Write-Output 'Product knowledge, evidence, filtering, stale revisions, roles and deletion passed.'
    } finally { Pop-Location }
} finally {
    if ($fixture -and !$fixture.HasExited) { Stop-Process -Id $fixture.Id -Force }
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    if ($process) { $process.WaitForExit(5000); $process.Dispose() }
    if ($database -notmatch '^EllamKnowledgeTest_[a-f0-9]{32}$') { throw 'Unexpected test database name' }
    $connection = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID(N'$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    $settings = Join-Path $env:AiSettings__Directory 'ai-settings.bin'
    if (Test-Path -LiteralPath $settings) { Remove-Item -LiteralPath $settings }
    foreach ($name in $names) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
}
