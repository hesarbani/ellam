param([switch]$LocalDB)
$server = if ($LocalDB) { '(localdb)\MSSQLLocalDB' } else { 'localhost' }
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$testDb = 'EllamIntegration_' + [guid]::NewGuid().ToString('N')
$logPath = Join-Path $env:TEMP ($testDb + '.out.log')
$errPath = Join-Path $env:TEMP ($testDb + '.err.log')
$process = $null
$savedEnv = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default')) { $savedEnv[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:ConnectionStrings__Ellam = "Server=$server;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'integration-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        $framework = ([xml](Get-Content -LiteralPath 'EllamAPI.csproj' -Raw)).Project.PropertyGroup.TargetFramework
        if ($framework -notmatch '^net[0-9]+[.][0-9]+$') { throw 'Expected a single API target framework.' }
        $appDll = "bin\Debug\$framework\EllamAPI.dll"
        & dotnet $appDll --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Test database initialization failed.' }
        $process = Start-Process -FilePath 'dotnet' -ArgumentList @($appDll,'--urls','http://127.0.0.1:5109') -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput $logPath -RedirectStandardError $errPath
        $ready = $false
        for ($attempt = 0; $attempt -lt 40; $attempt++) { try { $health = Invoke-WebRequest 'http://127.0.0.1:5109/health' -UseBasicParsing -TimeoutSec 2; if ($health.StatusCode -eq 200) { $ready = $true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'Test API did not become ready.' }
        $readiness = Invoke-RestMethod 'http://127.0.0.1:5109/health/ready'
        if ($readiness.status -ne 'ready') { throw 'Readiness did not confirm the migrated database.' }
        $migrationVersion = $null
        $migrationConnection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        try {
            $migrationConnection.Open()
            $cmd = $migrationConnection.CreateCommand()
            $cmd.CommandText = "DELETE FROM [__EFMigrationsHistory] OUTPUT DELETED.[ProductVersion] WHERE [MigrationId] = '20261128155444_AddOpportunities'"
            $migrationVersion = $cmd.ExecuteScalar()
            if (!$migrationVersion) { throw 'Could not simulate a pending migration.' }
            $notReady = $false
            try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/health/ready' -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 503) { $notReady = $true } }
            if (!$notReady) { throw 'Readiness accepted a pending migration.' }
            $cmd.CommandText = "INSERT INTO [QueuedJobs] ([Id],[Kind],[IdempotencyKey],[Payload],[Status],[Attempts],[AvailableAt],[CreatedAt]) VALUES (NEWID(),N'test',N'unique-test',N'{}',0,0,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET())"
            [void]$cmd.ExecuteNonQuery()
            $duplicateRejected = $false
            try { [void]$cmd.ExecuteNonQuery() } catch [System.Data.SqlClient.SqlException] { if ($_.Exception.Number -in @(2601, 2627)) { $duplicateRejected = $true } else { throw } }
            if (!$duplicateRejected) { throw 'Queue accepted the same idempotency key twice.' }
            $cmd.CommandText = "INSERT INTO [QueuedJobs] ([Id],[Kind],[IdempotencyKey],[Payload],[Status],[Attempts],[AvailableAt],[CreatedAt],[LastErrorCode]) VALUES (NEWID(),N'broken',N'failure-a',N'{}',0,1,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET(),N'failure'), (NEWID(),N'broken',N'failure-b',N'{}',3,1,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET(),NULL), (NEWID(),N'broken',N'failure-c',N'{}',4,1,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET(),NULL)"
            [void]$cmd.ExecuteNonQuery()
        } finally {
            if ($migrationConnection.State -eq 'Open' -and $migrationVersion) {
                [void]$cmd.Parameters.AddWithValue('@version', $migrationVersion)
                $cmd.CommandText = "IF NOT EXISTS (SELECT 1 FROM [__EFMigrationsHistory] WHERE [MigrationId] = '20261128155444_AddOpportunities') INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion]) VALUES ('20261128155444_AddOpportunities', @version)"
                [void]$cmd.ExecuteNonQuery()
            }
            $migrationConnection.Dispose()
        }
        $headers = @{ Origin = 'http://localhost:3000' }
        $login = @{ username = $env:Bootstrap__Username; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable session
        foreach ($oversized in @(@{ username = ('x' * 257); password = 'x' }, @{ username = $env:Bootstrap__Username; password = ('x' * 1025) })) {
            $rejectedOversized = $false
            try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body ($oversized | ConvertTo-Json -Compress) -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 401) { $rejectedOversized = $true } else { throw } }
            if (!$rejectedOversized) { throw 'Oversized login input was not rejected.' }
        }
        $jobs = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/jobs?page=1&pageSize=10&search=test' -Headers $headers -WebSession $session
        if ($jobs.total -ne 1 -or @($jobs.items).Count -ne 1 -or $jobs.items[0].PSObject.Properties.Name -contains 'payload') { throw 'Job monitoring did not return a sanitized page.' }
        $failed = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/jobs?page=1&pageSize=2&errorsOnly=true' -Headers $headers -WebSession $session
        if ($failed.total -ne 3 -or @($failed.items).Count -ne 2 -or @($failed.items | Where-Object { $_.kind -ne 'broken' }).Count -ne 0) { throw 'Error filter or server pagination failed.' }
        $allFailed = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/jobs?page=1&pageSize=10&errorsOnly=true' -Headers $headers -WebSession $session
        $reviewJob = @($allFailed.items | Where-Object { $_.status -eq 'NeedsReview' })[0]
        if (!$reviewJob) { throw 'Review fixture not found.' }
        $reviewUrl = "http://127.0.0.1:5109/api/v1/jobs/$($reviewJob.id)/reviews"
        $reviewBody = @{ action = 'AwaitingEvidence' } | ConvertTo-Json -Compress
        $null = Invoke-WebRequest $reviewUrl -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $reviewBody -UseBasicParsing
        $reviewPage = Invoke-RestMethod ($reviewUrl + '?page=1&pageSize=1') -Headers $headers -WebSession $session
        if ($reviewPage.total -ne 1 -or $reviewPage.items[0].action -ne 'AwaitingEvidence' -or $reviewPage.items[0].statusAtReview -ne 'NeedsReview') { throw 'Review history failed.' }
        $badAction = @{ action = 'Delivered' } | ConvertTo-Json -Compress
        $badActionRejected = $false
        try { $null = Invoke-WebRequest $reviewUrl -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $badAction -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $badActionRejected = $true } else { throw } }
        if (!$badActionRejected) { throw 'Unsupported review action was accepted.' }
        $badStatusRejected = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/jobs/$($jobs.items[0].id)/reviews" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $reviewBody -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $badStatusRejected = $true } else { throw } }
        if (!$badStatusRejected) { throw 'Review for a pending job was accepted.' }
        $product = @{ name = 'Integration product'; kind = 'Service'; description = 'Test'; pricingRule = 'Quote'; priceModel = 'Negotiated' } | ConvertTo-Json -Compress
        $createdProduct = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/products/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $product
        if ($createdProduct.name -ne 'Integration product') { throw 'Product creation failed.' }
        $productPage = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/products?page=1&pageSize=1&search=Integration' -Headers $headers -WebSession $session
        if ($productPage.total -ne 1 -or $productPage.items[0].id -ne $createdProduct.id -or $productPage.items[0].pricingRule -ne 'Quote') { throw 'Product pricing rule was not returned in the paged list.' }
        $organization = @{ name = 'Integration organization'; category = 'Test'; city = 'Test'; businessPhone = ''; sourceUrl = '' } | ConvertTo-Json -Compress
        $createdOrganization = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/organizations/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $organization
        if ($createdOrganization.name -ne 'Integration organization') { throw 'Organization creation failed.' }
        $opportunityBody = @{ title = 'Integration opportunity'; organizationId = $createdOrganization.id; productId = $createdProduct.id; evidence = 'Test evidence' } | ConvertTo-Json -Compress
        $opportunity = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/opportunities/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $opportunityBody
        if ($opportunity.stage -ne 'Identified' -or $opportunity.productId -ne $createdProduct.id) { throw 'Opportunity creation failed.' }
        foreach ($linkedUrl in @("http://127.0.0.1:5109/api/v1/products/$($createdProduct.id)", "http://127.0.0.1:5109/api/v1/organizations/$($createdOrganization.id)")) {
            $linkedDeleteRejected = $false
            try { $null = Invoke-WebRequest $linkedUrl -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $linkedDeleteRejected = $true } else { throw } }
            if (!$linkedDeleteRejected) { throw 'Referenced catalog item was deleted.' }
        }
        $unusedProduct = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/products/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $product
        $unusedOrganization = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/organizations/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $organization
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/products/$($unusedProduct.id)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/organizations/$($unusedOrganization.id)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        $raceProduct = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/products/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $product
        $raceOrganization = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/organizations/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $organization
        Add-Type -AssemblyName System.Net.Http
        $catalogConnection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        $catalogTx = $null; $catalogClient = $null; $catalogHandler = $null
        $raceOpportunityId = [guid]::NewGuid()
        try {
            $catalogConnection.Open()
            $catalogTx = $catalogConnection.BeginTransaction()
            $catalogCommand = $catalogConnection.CreateCommand(); $catalogCommand.Transaction = $catalogTx
            $catalogCommand.CommandText = 'INSERT INTO Opportunities (Id, OrganizationId, ProductId, Title, Evidence, Stage, Revision, CreatedAt) VALUES (@id,@org,@product,N''race'',N'''',0,1,SYSDATETIMEOFFSET())'
            [void]$catalogCommand.Parameters.Add('@id', [System.Data.SqlDbType]::UniqueIdentifier); $catalogCommand.Parameters['@id'].Value = $raceOpportunityId
            [void]$catalogCommand.Parameters.Add('@org', [System.Data.SqlDbType]::UniqueIdentifier); $catalogCommand.Parameters['@org'].Value = [guid]$raceOrganization.id
            [void]$catalogCommand.Parameters.Add('@product', [System.Data.SqlDbType]::UniqueIdentifier); $catalogCommand.Parameters['@product'].Value = [guid]$raceProduct.id
            [void]$catalogCommand.ExecuteNonQuery()
            $catalogHandler = [System.Net.Http.HttpClientHandler]::new(); $catalogHandler.UseProxy = $false; $catalogHandler.CookieContainer = $session.Cookies
            $catalogClient = [System.Net.Http.HttpClient]::new($catalogHandler); $catalogClient.DefaultRequestHeaders.Add('Origin', 'http://localhost:3000')
            $pendingProductDelete = $catalogClient.DeleteAsync("http://127.0.0.1:5109/api/v1/products/$($raceProduct.id)")
            $pendingOrganizationDelete = $catalogClient.DeleteAsync("http://127.0.0.1:5109/api/v1/organizations/$($raceOrganization.id)")
            if ($pendingProductDelete.Wait(500) -or $pendingOrganizationDelete.Wait(500)) { throw 'Catalog delete completed before linked opportunity committed.' }
            $catalogTx.Commit(); $catalogTx = $null
            $productFinished = $pendingProductDelete.Wait(15000); $organizationFinished = $pendingOrganizationDelete.Wait(15000)
            $productStatus = if ($productFinished) { [int]$pendingProductDelete.Result.StatusCode } else { 0 }
            $organizationStatus = if ($organizationFinished) { [int]$pendingOrganizationDelete.Result.StatusCode } else { 0 }
            if ($productStatus -ne 404 -or $organizationStatus -ne 404) {
                throw "Concurrent catalog delete returned product=$productStatus organization=$organizationStatus."
            }
            Write-Output 'Concurrent catalog delete protected both linked items with HTTP 404.'
            $catalogCommand.Transaction = $null; $catalogCommand.CommandText = 'DELETE FROM Opportunities WHERE Id=@id'
            if ($catalogCommand.ExecuteNonQuery() -ne 1) { throw 'Linked opportunity was not preserved.' }
            # Reverse the commit order. A create waiting on product deletion must fail cleanly.
            $removed = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/products/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $product
            $catalogTx = $catalogConnection.BeginTransaction()
            $catalogCommand.Transaction = $catalogTx
            $catalogCommand.CommandText = 'DELETE FROM Products WHERE Id=@product'
            $catalogCommand.Parameters['@product'].Value = [guid]$removed.id
            if ($catalogCommand.ExecuteNonQuery() -ne 1) { throw 'Deletion fixture missing.' }
            $body = @{title='Race after delete';organizationId=$raceOrganization.id;productId=$removed.id;evidence='Test'} | ConvertTo-Json -Compress
            $content = [System.Net.Http.StringContent]::new($body,[Text.Encoding]::UTF8,'application/json')
            try {
                $pendingCreate = $catalogClient.PostAsync('http://127.0.0.1:5109/api/v1/opportunities/', $content)
                if ($pendingCreate.Wait(500)) { throw 'Opportunity creation did not wait for product deletion.' }
                $catalogTx.Commit(); $catalogTx = $null
                if (!$pendingCreate.Wait(15000) -or [int]$pendingCreate.Result.StatusCode -ne 400) { throw 'Opportunity creation did not reject a concurrently deleted product.' }
                $pendingCreate.Result.Dispose()
                Write-Output 'Concurrent opportunity creation rejected the deleted product with HTTP 400.'
            } finally { $content.Dispose() }
        } finally {
            if ($catalogTx) { $catalogTx.Rollback(); $catalogTx.Dispose() }
            if ($catalogClient) { $catalogClient.Dispose() }
            if ($catalogHandler) { $catalogHandler.Dispose() }
            $catalogConnection.Dispose()
        }
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/products/$($raceProduct.id)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/organizations/$($raceOrganization.id)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        $fixtureBody = @{ title = 'Opportunity version fixture'; organizationId = $createdOrganization.id; productId = $createdProduct.id; evidence = 'Evidence' } | ConvertTo-Json -Compress
        $fixture = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/opportunities/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $fixtureBody
        $fixtureUrl = "http://127.0.0.1:5109/api/v1/opportunities/$($fixture.id)"
        $missingRevision = $false
        try { $null = Invoke-WebRequest $fixtureUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $fixtureBody -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $missingRevision = $true } else { throw } }
        if (!$missingRevision) { throw 'Opportunity update without revision was accepted.' }
        $fixtureEdit = @{ title = 'Opportunity version updated'; organizationId = $createdOrganization.id; productId = $createdProduct.id; evidence = 'Evidence'; revision = $fixture.revision } | ConvertTo-Json -Compress
        $fixtureUpdated = Invoke-RestMethod $fixtureUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $fixtureEdit
        if ($fixtureUpdated.revision -ne ($fixture.revision + 1)) { throw 'Opportunity revision did not advance.' }
        $staleUpdate = $false
        try { $null = Invoke-WebRequest $fixtureUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $fixtureEdit -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleUpdate = $true } else { throw } }
        if (!$staleUpdate) { throw 'Stale opportunity update was accepted.' }
        $staleDelete = $false
        try { $null = Invoke-WebRequest "${fixtureUrl}?revision=$($fixture.revision)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleDelete = $true } else { throw } }
        if (!$staleDelete) { throw 'Stale opportunity deletion was accepted.' }
        $missingLostReason = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/opportunities/$($fixture.id)/stage" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body (@{ revision = $fixtureUpdated.revision; stage = 'Lost' } | ConvertTo-Json -Compress) -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $missingLostReason = $true } else { throw } }
        if (!$missingLostReason) { throw 'Opportunity was marked lost without a reason.' }
        $null = Invoke-WebRequest "${fixtureUrl}?revision=$($fixtureUpdated.revision)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        # Exceed the list endpoint's 100-record cap to verify the report uses SQL aggregation.
        $reportConnection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        try {
            $reportConnection.Open()
            $reportCommand = $reportConnection.CreateCommand()
            $reportCommand.CommandText = 'INSERT INTO Opportunities (Id, OrganizationId, ProductId, Title, Evidence, Stage, Revision, CreatedAt) SELECT NEWID(), OrganizationId, ProductId, Title, Evidence, Stage, Revision, CreatedAt FROM Opportunities WHERE Id = @id;'
            [void]$reportCommand.Parameters.Add('@id', [System.Data.SqlDbType]::UniqueIdentifier)
            $reportCommand.Parameters['@id'].Value = [guid]$opportunity.id
            for ($i = 0; $i -lt 100; $i++) { [void]$reportCommand.ExecuteNonQuery() }
        } finally { $reportConnection.Dispose() }
        $invalidOpportunity = @{ title = 'Invalid'; organizationId = [guid]::NewGuid().ToString(); productId = $createdProduct.id; evidence = '' } | ConvertTo-Json -Compress
        $rejected = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/opportunities/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $invalidOpportunity -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $rejected = $true } }
        if (!$rejected) { throw 'Opportunity with missing organization was accepted.' }
        $contact = @{ organizationId = $createdOrganization.id; name = 'Integration contact'; businessPhone = '02100000000'; position = 'Test'; doNotContact = $true } | ConvertTo-Json -Compress
        $createdContact = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/contacts/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $contact
        $contactUpdate = @{ organizationId = $createdOrganization.id; name = 'Integration contact'; businessPhone = '02100000000'; position = 'Test'; doNotContact = $false } | ConvertTo-Json -Compress
        $updatedContact = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/contacts/$($createdContact.id)" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $contactUpdate
        if (!$updatedContact.doNotContact) { throw 'A generic edit cleared the do-not-contact flag.' }
        $permissionUrl = "http://127.0.0.1:5109/api/v1/contacts/$($createdContact.id)/permissions/"
        $grant = @{ channel = 'Sms'; purpose = 'marketing'; decision = 'Granted'; evidence = 'Test only' } | ConvertTo-Json -Compress
        $suppressedGrantRejected = $false
        try { $null = Invoke-WebRequest $permissionUrl -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $grant -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $suppressedGrantRejected = $true } }
        if (!$suppressedGrantRejected) { throw 'Consent was granted to a suppressed contact.' }
        $missingDecision = @{ channel = 'Sms'; purpose = 'marketing'; evidence = 'Test only' } | ConvertTo-Json -Compress
        $missingRejected = $false
        try { $null = Invoke-WebRequest $permissionUrl -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $missingDecision -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $missingRejected = $true } }
        if (!$missingRejected) { throw 'A missing decision was accepted.' }
        $revoke = @{ channel = 'Sms'; purpose = 'marketing'; decision = 'Revoked'; evidence = 'Test withdrawal' } | ConvertTo-Json -Compress
        $recorded = Invoke-RestMethod $permissionUrl -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $revoke
        if ($recorded.decision -ne 'Revoked' -or @((Invoke-RestMethod $permissionUrl -Headers $headers -WebSession $session)).Count -ne 1) { throw 'Consent evidence was not persisted.' }
        $permissionPage = Invoke-RestMethod ($permissionUrl + 'paged?page=1&pageSize=1') -Headers $headers -WebSession $session
        if ($permissionPage.total -ne 1 -or @($permissionPage.items).Count -ne 1) { throw 'Permission paging failed.' }
        # Simulate a prior event recorded by an instance with a clock ahead.
        $clockConnection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        try {
            $clockConnection.Open()
            $clockCommand = $clockConnection.CreateCommand()
            $clockCommand.CommandText = 'UPDATE ContactPermissions SET RecordedAt = DATEADD(day, 1, SYSUTCDATETIME()) WHERE Id = @id; SELECT RecordedAt FROM ContactPermissions WHERE Id = @id'
            [void]$clockCommand.Parameters.Add('@id', [System.Data.SqlDbType]::UniqueIdentifier)
            $clockCommand.Parameters['@id'].Value = [guid]$recorded.id
            $futureTime = [DateTimeOffset]$clockCommand.ExecuteScalar()
        } finally { $clockConnection.Dispose() }
        $later = Invoke-RestMethod $permissionUrl -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $revoke
        if ([DateTimeOffset]$later.recordedAt -le $futureTime) { throw 'Permission event order did not advance past the previous timestamp.' }
        $latestPage = Invoke-RestMethod ($permissionUrl + 'paged?page=1&pageSize=1') -Headers $headers -WebSession $session
        if ($latestPage.items[0].id -ne $later.id) { throw 'Newest permission event was not ordered first.' }
        $suppressedDeleteRejected = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/contacts/$($createdContact.id)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $suppressedDeleteRejected = $true } else { throw } }
        if (!$suppressedDeleteRejected) { throw 'Suppressed contact deletion was accepted.' }
        $deletionBody = @{ organizationId = $createdOrganization.id; name = 'Delete evidence fixture'; businessPhone = ''; position = ''; doNotContact = $false } | ConvertTo-Json -Compress
        $deletionContact = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/contacts/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $deletionBody
        $deletionUrl = "http://127.0.0.1:5109/api/v1/contacts/$($deletionContact.id)"
        $null = Invoke-RestMethod ($deletionUrl + '/permissions/') -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $revoke
        $evidenceDeleteRejected = $false
        try { $null = Invoke-WebRequest $deletionUrl -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $evidenceDeleteRejected = $true } else { throw } }
        if (!$evidenceDeleteRejected) { throw 'Contact with permission evidence was deleted.' }
        $deletable = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/contacts/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $deletionBody
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/contacts/$($deletable.id)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        foreach ($action in @('submit','publish')) {
            $statusRequest = @{action=$action;expectedUpdatedAt=$createdProduct.updatedAt} | ConvertTo-Json -Compress
            $createdProduct = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/products/$($createdProduct.id)/status" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $statusRequest
        }
        $segmentRequest = @{name='Test';description='Synthetic';productId=$createdProduct.id;city='';province='';partyType=''} | ConvertTo-Json -Compress
        $segment = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/customer-segments/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $segmentRequest
        $campaign = @{ name = 'Integration campaign'; product = 'Integration product'; audience = 'Test'; audienceSegmentId = $segment.id; messageContent = 'Test'; deliveryChannel = 'Sms'; purpose = 'fixture'; goal = 'Inquiry'; channel = 'Manual'; budget = 100; startsOn = '2026-11-28'; endsOn = '2026-12-01' } | ConvertTo-Json -Compress
        $createdCampaign = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/campaigns/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $campaign
        if ($createdCampaign.status -ne 'Draft') { throw 'Campaign must start as Draft.' }
        $campaignUrl = "http://127.0.0.1:5109/api/v1/campaigns/$($createdCampaign.id)"
        $missingVersionRejected = $false
        try { $null = Invoke-WebRequest $campaignUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $campaign -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $missingVersionRejected = $true } else { throw } }
        if (!$missingVersionRejected) { throw 'Campaign edit without revision was accepted.' }
        $edit = @{ name = 'Integration campaign updated'; product = 'Integration product'; audience = 'Test'; audienceSegmentId = $segment.id; messageContent = 'Test'; deliveryChannel = 'Sms'; purpose = 'fixture'; goal = 'Inquiry'; channel = 'Manual'; budget = 100; startsOn = '2026-11-28'; endsOn = '2026-12-01'; revision = $createdCampaign.revision } | ConvertTo-Json -Compress
        $updatedCampaign = Invoke-RestMethod $campaignUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $edit
        if ($updatedCampaign.revision -ne ($createdCampaign.revision + 1)) { throw 'Campaign edit did not advance revision.' }
        $staleEdit = @{ name = 'Stale overwrite'; product = 'Integration product'; audience = 'Test'; audienceSegmentId = $segment.id; messageContent = 'Test'; deliveryChannel = 'Sms'; purpose = 'fixture'; goal = 'Inquiry'; channel = 'Manual'; budget = 100; startsOn = '2026-11-28'; endsOn = '2026-12-01'; revision = $createdCampaign.revision } | ConvertTo-Json -Compress
        $staleEditRejected = $false
        try { $null = Invoke-WebRequest $campaignUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $staleEdit -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleEditRejected = $true } else { throw } }
        $campaignAfterStale = Invoke-RestMethod $campaignUrl -Headers $headers -WebSession $session
        if (!$staleEditRejected -or $campaignAfterStale.name -ne $updatedCampaign.name -or $campaignAfterStale.revision -ne $updatedCampaign.revision) { throw 'Stale edit changed the campaign.' }
        $deleteFixture = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/campaigns/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $campaign
        $deleteUrl = "http://127.0.0.1:5109/api/v1/campaigns/$($deleteFixture.id)"
        $missingDeleteRevisionRejected = $false
        try { $null = Invoke-WebRequest $deleteUrl -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $missingDeleteRevisionRejected = $true } else { throw } }
        if (!$missingDeleteRevisionRejected) { throw 'Campaign delete without revision was accepted.' }
        $deleteEdit = @{ name = 'Changed before delete'; product = 'Integration product'; audienceSegmentId = $segment.id; revision = $deleteFixture.revision } | ConvertTo-Json -Compress
        $deleteUpdated = Invoke-RestMethod $deleteUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $deleteEdit
        $staleDeleteRejected = $false
        try { $null = Invoke-WebRequest ($deleteUrl + '?revision=' + $deleteFixture.revision) -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleDeleteRejected = $true } else { throw } }
        if (!$staleDeleteRejected -or (Invoke-RestMethod $deleteUrl -Headers $headers -WebSession $session).name -ne 'Changed before delete') { throw 'Stale campaign delete was not rejected.' }
        $deleted = Invoke-WebRequest ($deleteUrl + '?revision=' + $deleteUpdated.revision) -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        if ($deleted.StatusCode -ne 204) { throw 'Current campaign delete did not succeed.' }
        $deletedAbsent = $false
        try { $null = Invoke-WebRequest $deleteUrl -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $deletedAbsent = $true } else { throw } }
        if (!$deletedAbsent) { throw 'Deleted campaign still exists.' }
        $preview = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/campaigns/$($createdCampaign.id)/preview" -Headers $headers -WebSession $session
        if (!$preview.canSubmitForReview -or @($preview.activationBlockers).Count -eq 0) { throw 'Campaign preview did not report the correct gates.' }
        $revision = @{ revision = $preview.revision } | ConvertTo-Json -Compress
        $reviewed = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/campaigns/$($createdCampaign.id)/submit-review" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $revision
        if ($reviewed.status -ne 'Review') { throw 'Campaign did not enter review.' }
        $reviewList = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/campaign-reviews?page=1&pageSize=1&search=Integration' -Headers $headers -WebSession $session
        if ($reviewList.total -ne 1 -or $reviewList.items[0].id -ne $createdCampaign.id) { throw 'Campaign review list did not contain the review.' }
        $staleRejected = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/campaigns/$($createdCampaign.id)/submit-review" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $revision -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleRejected = $true } }
        if (!$staleRejected) { throw 'Stale review request was not rejected.' }
        $nextRevision = @{ revision = $reviewed.revision } | ConvertTo-Json -Compress
        $returned = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/campaigns/$($createdCampaign.id)/return-draft" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $nextRevision
        if ($returned.status -ne 'Draft') { throw 'Campaign did not return to draft.' }
        $revisedBody = @{ name = 'Changed after review'; product = 'Integration product'; audience = 'Test'; audienceSegmentId = $segment.id; messageContent = 'Test'; deliveryChannel = 'Sms'; purpose = 'fixture'; goal = 'Inquiry'; channel = 'Manual'; budget = 100; startsOn = '2026-11-28'; endsOn = '2026-12-01'; revision = $returned.revision } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod $campaignUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $revisedBody
        $history = Invoke-RestMethod ($campaignUrl + '/reviews?page=1&pageSize=1') -Headers $headers -WebSession $session
        if ($history.total -ne 1 -or $history.items[0].snapshot.name -ne $updatedCampaign.name -or $history.items[0].snapshot.draftRevision -ne $updatedCampaign.revision -or $history.items[0].reviewRevision -ne $reviewed.revision) { throw 'Reviewed campaign snapshot did not retain the submitted version.' }
        $reviewList = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/campaign-reviews?page=1&pageSize=1' -Headers $headers -WebSession $session
        if ($reviewList.total -ne 0) { throw 'Draft campaign appeared in review list.' }
        $invalidCampaign = @{ name = 'Invalid campaign'; product = ('x' * 201); audience = ''; goal = ''; channel = ''; budget = 0 } | ConvertTo-Json -Compress
        $invalidRejected = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/campaigns/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $invalidCampaign -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $invalidRejected = $true } }
        if (!$invalidRejected) { throw 'Invalid campaign input was not rejected.' }
        $source = @{ name = 'Integration source'; baseUrl = 'https://example.com/'; notes = 'Pending review' } | ConvertTo-Json -Compress
        $createdSource = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/sources/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $source
        if ($createdSource.status -ne 'Pending') { throw 'Source must start as Pending.' }
        $versionFixtureBody = @{ name = 'Version fixture'; baseUrl = 'https://example.org/'; notes = '' } | ConvertTo-Json -Compress
        $versionFixture = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/sources/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $versionFixtureBody
        $fixtureUrl = "http://127.0.0.1:5109/api/v1/sources/$($versionFixture.id)"
        $missingSourceRevision = $false
        try { $null = Invoke-WebRequest $fixtureUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $versionFixtureBody -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $missingSourceRevision = $true } else { throw } }
        if (!$missingSourceRevision) { throw 'Source update without revision was accepted.' }
        $validSourceEdit = @{ name = 'Version fixture updated'; baseUrl = 'https://example.org/'; notes = ''; revision = $versionFixture.revision } | ConvertTo-Json -Compress
        $newFixture = Invoke-RestMethod $fixtureUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $validSourceEdit
        $staleSourceEdit = $false
        try { $null = Invoke-WebRequest $fixtureUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $validSourceEdit -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleSourceEdit = $true } else { throw } }
        $staleSourceDelete = $false
        try { $null = Invoke-WebRequest ($fixtureUrl + '?revision=' + $versionFixture.revision) -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleSourceDelete = $true } else { throw } }
        if (!$staleSourceEdit -or !$staleSourceDelete -or (Invoke-RestMethod $fixtureUrl -Headers $headers -WebSession $session).name -ne 'Version fixture updated') { throw 'Stale source request changed or deleted the source.' }
        $null = Invoke-WebRequest ($fixtureUrl + '?revision=' + $newFixture.revision) -Method Delete -Headers $headers -WebSession $session -UseBasicParsing
        $sourceList = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/source-reviews?page=1&pageSize=1&search=Integration' -Headers $headers -WebSession $session
        if ($sourceList.total -ne 1 -or $sourceList.items[0].id -ne $createdSource.id) { throw 'Source review list did not contain the pending source.' }
        $previewRequest = @{ url = 'https://example.com/' } | ConvertTo-Json -Compress
        $unapprovedBlocked = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/sources/$($createdSource.id)/preview" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $previewRequest -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $unapprovedBlocked = $true } }
        if (!$unapprovedBlocked) { throw 'Unapproved source was not blocked.' }
        $sourceReview = @{ revision = $createdSource.revision; evidence = 'Test evidence'; termsReviewed = $true } | ConvertTo-Json -Compress
        $approved = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/sources/$($createdSource.id)/approve-access" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $sourceReview
        if ($approved.status -ne 'Approved') { throw 'Source was not approved.' }
        $sourceList = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/source-reviews?page=1&pageSize=1' -Headers $headers -WebSession $session
        if ($sourceList.total -ne 0) { throw 'Approved source appeared in review list.' }
        $taskBody = @{ title = 'Integration task'; assignee = 'Sales'; dueOn = '2026-12-01'; opportunityId = $opportunity.id } | ConvertTo-Json -Compress
        $task = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/tasks/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $taskBody
        if ($task.status -ne 'Open' -or $task.opportunityId -ne $opportunity.id) { throw 'Task must start Open and link to its opportunity.' }
        $versionFixtureBody = @{ title = 'Task version fixture'; assignee = 'Sales'; dueOn = '2026-12-01' } | ConvertTo-Json -Compress
        $versionFixture = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/tasks/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $versionFixtureBody
        $versionUrl = "http://127.0.0.1:5109/api/v1/tasks/$($versionFixture.id)"
        $missingTaskVersion = $false
        try { $null = Invoke-WebRequest $versionUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $versionFixtureBody -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $missingTaskVersion = $true } else { throw } }
        if (!$missingTaskVersion) { throw 'Task update without revision was accepted.' }
        $versionEdit = @{ title = 'Task version fixture updated'; assignee = 'Sales'; dueOn = '2026-12-01'; revision = $versionFixture.revision } | ConvertTo-Json -Compress
        $versionUpdated = Invoke-RestMethod $versionUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $versionEdit
        if ($versionUpdated.revision -ne ($versionFixture.revision + 1)) { throw 'Task revision did not advance.' }
        $staleTaskEdit = $false
        try { $null = Invoke-WebRequest $versionUrl -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $versionEdit -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleTaskEdit = $true } else { throw } }
        if (!$staleTaskEdit) { throw 'Stale task update was accepted.' }
        $staleTaskDelete = $false
        try { $null = Invoke-WebRequest "${versionUrl}?revision=$($versionFixture.revision)" -Method Delete -Headers $headers -WebSession $session -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $staleTaskDelete = $true } else { throw } }
        if (!$staleTaskDelete) { throw 'Stale task deletion was accepted.' }
        $cancelledTask = Invoke-RestMethod "${versionUrl}/cancel" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body (@{ revision = $versionUpdated.revision } | ConvertTo-Json -Compress)
        if ($cancelledTask.status -ne 'Cancelled') { throw 'Task cancellation failed.' }
        $taskRevision = @{ revision = $task.revision } | ConvertTo-Json -Compress
        $startedTask = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/tasks/$($task.id)/start" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $taskRevision
        if ($startedTask.status -ne 'InProgress' -or $startedTask.revision -ne ($task.revision + 1)) { throw 'Task start transition failed.' }
        $taskRevision = @{ revision = $startedTask.revision } | ConvertTo-Json -Compress
        $completedTask = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/tasks/$($task.id)/complete" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $taskRevision
        if ($completedTask.status -ne 'Completed') { throw 'Task completion failed.' }
        $invalidStage = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/opportunities/$($opportunity.id)/stage" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body (@{ revision = $opportunity.revision; stage = 'Proposal' } | ConvertTo-Json -Compress) -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $invalidStage = $true } else { throw } }
        if (!$invalidStage) { throw 'Opportunity skipped a sales stage.' }
        foreach ($stage in @('Qualified', 'Proposal', 'Negotiation', 'Won')) {
            $opportunity = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/opportunities/$($opportunity.id)/stage" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body (@{ revision = $opportunity.revision; stage = $stage } | ConvertTo-Json -Compress)
            if ($opportunity.stage -ne $stage) { throw "Opportunity stage transition to $stage failed." }
        }
        $taskConnection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        try {
            $taskConnection.Open()
            $taskCommand = $taskConnection.CreateCommand()
            $taskCommand.CommandText = 'INSERT INTO SalesTasks (Id, Title, Assignee, DueOn, Status, Revision, CreatedAt) SELECT NEWID(), Title, Assignee, DueOn, 0, Revision, CreatedAt FROM SalesTasks WHERE Id = @id;'
            [void]$taskCommand.Parameters.Add('@id', [System.Data.SqlDbType]::UniqueIdentifier)
            $taskCommand.Parameters['@id'].Value = [guid]$task.id
            for ($i = 0; $i -lt 100; $i++) { [void]$taskCommand.ExecuteNonQuery() }
        } finally { $taskConnection.Dispose() }
        $lastTaskPage = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/tasks?page=6&pageSize=20&search=Integration' -Headers $headers -WebSession $session
        if ($lastTaskPage.total -ne 101 -or $lastTaskPage.page -ne 6 -or @($lastTaskPage.items).Count -ne 1) { throw 'Task pagination failed beyond 100 records.' }
        $outside = @{ url = 'https://example.org/' } | ConvertTo-Json -Compress
        $outsideBlocked = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/sources/$($createdSource.id)/preview" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $outside -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $outsideBlocked = $true } }
        if (!$outsideBlocked) { throw 'Off-scope source URL was not blocked.' }
        $sourceRevision = @{ revision = $approved.revision } | ConvertTo-Json -Compress
        $suspended = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/sources/$($createdSource.id)/suspend" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $sourceRevision
        if ($suspended.status -ne 'Suspended') { throw 'Source was not suspended.' }
        $otherSourceBody = @{ name = 'Other source'; baseUrl = 'https://example.org/'; notes = '' } | ConvertTo-Json -Compress
        $otherSource = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/sources/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $otherSourceBody
        $otherReview = @{ revision = $otherSource.revision; evidence = "Refers to $($createdSource.id)"; termsReviewed = $true } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod "http://127.0.0.1:5109/api/v1/sources/$($otherSource.id)/approve-access" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $otherReview
        $sourceAuditUrl = "http://127.0.0.1:5109/api/v1/audit/sources/$($createdSource.id)"
        $sourceAuditFirst = Invoke-RestMethod "${sourceAuditUrl}?page=1&pageSize=1" -Headers $headers -WebSession $session
        $sourceAuditSecond = Invoke-RestMethod "${sourceAuditUrl}?page=2&pageSize=1" -Headers $headers -WebSession $session
        if ($sourceAuditFirst.total -ne 2 -or $sourceAuditSecond.total -ne 2 -or $sourceAuditFirst.items[0].entityId -ne $createdSource.id -or $sourceAuditSecond.items[0].entityId -ne $createdSource.id -or $sourceAuditFirst.items[0].action -eq $sourceAuditSecond.items[0].action) { throw 'Exact source audit or pagination failed.' }
        $events = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/audit/events' -Headers $headers -WebSession $session
        if (@($events).Count -lt 4) { throw 'Review events were not recorded.' }
        $eventPage = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/audit/events/paged?page=1&pageSize=2' -Headers $headers -WebSession $session
        if ($eventPage.total -lt 4 -or @($eventPage.items).Count -ne 2) { throw 'Audit pagination failed.' }
        $summary = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/reports/overview' -Headers $headers -WebSession $session
        if ($summary.products -ne 1 -or $summary.contacts -ne 2 -or $summary.draftCampaigns -ne 1) { throw 'Dashboard counts did not match stored records.' }
        $salesSummary = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/reports/sales' -Headers $headers -WebSession $session
        if ($salesSummary.opportunities -ne 101 -or $salesSummary.identified -ne 100 -or $salesSummary.won -ne 1 -or $salesSummary.open -ne 100 -or $salesSummary.completed -ne 1 -or $salesSummary.cancelled -ne 1) { throw 'Sales report counts did not match stored records.' }
        $opportunityPage = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/opportunities?page=6&pageSize=20&search=Integration' -Headers $headers -WebSession $session
        if ($opportunityPage.total -ne 101 -or @($opportunityPage.items).Count -ne 1) { throw 'Opportunity paging failed beyond 100 records.' }
        $result = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/products/' -Headers $headers -WebSession $session
        if (@($result).Count -ne 1) { throw 'Product query failed.' }
        $analyst = @{ username = 'integration-analyst'; password = $env:Bootstrap__Password; role = 'Analyst' } | ConvertTo-Json -Compress
        $createdAnalyst = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/users' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $analyst
        $createdAudit = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/audit/events/paged?search=AccountCreated' -Headers $headers -WebSession $session
        if ($createdAudit.total -ne 1 -or $createdAudit.items[0].entityId -ne $createdAnalyst.id -or $createdAudit.items[0].evidence -ne 'Analyst') { throw 'Account creation audit event was not recorded.' }
        $duplicateRejected = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/users' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $analyst -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 400) { $duplicateRejected = $true } else { throw } }
        if (!$duplicateRejected) { throw 'Duplicate username was accepted.' }
        $createdAudit = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/audit/events/paged?search=AccountCreated' -Headers $headers -WebSession $session
        if ($createdAudit.total -ne 1) { throw 'Rejected account creation was audited as successful.' }
        $analystLogin = @{ username = 'integration-analyst'; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $analystLogin -SessionVariable analystSession
        $userPage = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/users/paged?page=1&pageSize=1&search=integration' -Headers $headers -WebSession $session
        if ($userPage.total -ne 2 -or @($userPage.items).Count -ne 1) { throw 'User pagination failed.' }
        $adminUser = @{ username = 'secondary-admin'; password = $env:Bootstrap__Password; role = 'Admin' } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/users' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $adminUser
        $adminLogin = @{ username = 'secondary-admin'; password = $env:Bootstrap__Password } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $adminLogin -SessionVariable adminSession
        $adminHistory = Invoke-RestMethod $reviewUrl -Headers $headers -WebSession $adminSession
        if ($adminHistory.total -ne 1) { throw 'Admin could not read review history.' }
        $adminReviewForbidden = $false
        try { $null = Invoke-WebRequest $reviewUrl -Method Post -Headers $headers -WebSession $adminSession -ContentType 'application/json' -Body $reviewBody -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $adminReviewForbidden = $true } else { throw } }
        if (!$adminReviewForbidden) { throw 'Admin was allowed to write a review.' }
        $usersForbidden = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/users/paged?page=1' -WebSession $analystSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $usersForbidden = $true } }
        if (!$usersForbidden) { throw 'Analyst was not blocked from paged users.' }
        $forbidden = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/products/' -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body $product -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $forbidden = $true } }
        if (!$forbidden) { throw 'Analyst was not blocked from creating products.' }
        $auditForbidden = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/audit/events' -WebSession $analystSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $auditForbidden = $true } }
        if (!$auditForbidden) { throw 'Analyst was not blocked from the audit log.' }
        $sourceAuditForbidden = $false
        try { $null = Invoke-WebRequest $sourceAuditUrl -WebSession $analystSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $sourceAuditForbidden = $true } }
        if (!$sourceAuditForbidden) { throw 'Analyst was not blocked from source audit.' }
        $jobsForbidden = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/jobs' -WebSession $analystSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $jobsForbidden = $true } }
        if (!$jobsForbidden) { throw 'Analyst was not blocked from job monitoring.' }
        $reviewForbidden = $false
        try { $null = Invoke-WebRequest $reviewUrl -Method Post -Headers $headers -WebSession $analystSession -ContentType 'application/json' -Body $reviewBody -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 403) { $reviewForbidden = $true } else { throw } }
        if (!$reviewForbidden) { throw 'Analyst was not blocked from recording reviews.' }
        $raceContactBody = @{ organizationId = $createdOrganization.id; name = 'Permission race'; businessPhone = ''; position = ''; doNotContact = $false } | ConvertTo-Json -Compress
        $raceContact = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/contacts/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $raceContactBody
        $incomplete = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/contacts-incomplete?page=1&pageSize=1&search=Permission' -Headers $headers -WebSession $session
        if ($incomplete.total -ne 1 -or $incomplete.items[0].id -ne $raceContact.id) { throw 'Incomplete-contact filter did not find the missing details.' }
        $completeExcluded = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/contacts-incomplete?page=1&pageSize=1&search=Integration' -Headers $headers -WebSession $session
        if ($completeExcluded.total -ne 0) { throw 'Complete contact appeared in incomplete-contact filter.' }
        Add-Type -AssemblyName System.Net.Http
        $raceConnection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        $raceTransaction = $null; $client = $null; $handler = $null
        try {
            $raceConnection.Open()
            $raceTransaction = $raceConnection.BeginTransaction()
            $raceCommand = $raceConnection.CreateCommand(); $raceCommand.Transaction = $raceTransaction
            $raceCommand.CommandText = 'UPDATE [Contacts] SET [DoNotContact]=1 WHERE [Id]=@id'
            [void]$raceCommand.Parameters.Add('@id', [System.Data.SqlDbType]::UniqueIdentifier)
            $raceCommand.Parameters['@id'].Value = [guid]$raceContact.id
            [void]$raceCommand.ExecuteNonQuery()
            $handler = [System.Net.Http.HttpClientHandler]::new(); $handler.UseProxy = $false; $handler.CookieContainer = $session.Cookies
            $client = [System.Net.Http.HttpClient]::new($handler); $client.DefaultRequestHeaders.Add('Origin', 'http://localhost:3000')
            $body = [System.Net.Http.StringContent]::new($grant, [System.Text.Encoding]::UTF8, 'application/json')
            $pending = $client.PostAsync("http://127.0.0.1:5109/api/v1/contacts/$($raceContact.id)/permissions/", $body)
            if ($pending.Wait(500)) { throw 'Permission write completed while suppression update was uncommitted.' }
            $raceTransaction.Commit(); $raceTransaction = $null
            if (!$pending.Wait(15000) -or [int]$pending.Result.StatusCode -ne 400) { throw 'Concurrent suppression did not reject the subsequent permission grant.' }
            $deleteRaceContact = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/contacts/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $deletionBody
            $raceTransaction = $raceConnection.BeginTransaction()
            $raceCommand.Transaction = $raceTransaction
            $raceCommand.Parameters['@id'].Value = [guid]$deleteRaceContact.id
            [void]$raceCommand.ExecuteNonQuery()
            $pendingDelete = $client.DeleteAsync("http://127.0.0.1:5109/api/v1/contacts/$($deleteRaceContact.id)")
            if ($pendingDelete.Wait(500)) { throw 'Contact deletion completed before suppression committed.' }
            $raceTransaction.Commit(); $raceTransaction = $null
            if (!$pendingDelete.Wait(15000) -or [int]$pendingDelete.Result.StatusCode -ne 404) { throw 'Concurrent suppression did not prevent contact deletion.' }
        } finally {
            if ($raceTransaction) { $raceTransaction.Rollback(); $raceTransaction.Dispose() }
            if ($client) { $client.Dispose() }
            if ($handler) { $handler.Dispose() }
            $raceConnection.Dispose()
        }
        $disable = @{ disabled = $true } | ConvertTo-Json -Compress
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/users/$($createdAnalyst.id)/availability" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $disable -UseBasicParsing
        $disabledPage = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/users/paged?search=integration-analyst' -Headers $headers -WebSession $session
        if (@($disabledPage.items).Count -ne 1 -or !$disabledPage.items[0].disabled) { throw 'User list did not report administrative disabling.' }
        $disabledRejected = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/auth/me' -WebSession $analystSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 401) { $disabledRejected = $true } }
        if (!$disabledRejected) { throw 'Disabled account session remained valid.' }
        $enable = @{ disabled = $false } | ConvertTo-Json -Compress
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/users/$($createdAnalyst.id)/availability" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $enable -UseBasicParsing
        $stillRevoked = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/auth/me' -WebSession $analystSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 401) { $stillRevoked = $true } }
        if (!$stillRevoked) { throw 'Re-enabling restored a previously revoked session.' }
        $userList = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/users' -Headers $headers -WebSession $session
        $ownerInfo = $userList | Where-Object { $_.userName -eq $env:Bootstrap__Username } | Select-Object -First 1
        if (!$ownerInfo.id) { throw 'Owner was not found in user list.' }
        $selfDisabled = $false
        try { $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/users/$($ownerInfo.id)/availability" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $disable -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $selfDisabled = $true } else { throw } }
        if (!$selfDisabled) { throw 'Owner could disable their own account.' }
        $newRole = @{ role = 'Sales' } | ConvertTo-Json -Compress
        $null = Invoke-WebRequest "http://127.0.0.1:5109/api/v1/users/$($createdAnalyst.id)/role" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $newRole -UseBasicParsing
        $roleAudit = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/audit/events/paged?search=RoleChanged' -Headers $headers -WebSession $session
        if ($roleAudit.total -ne 1 -or $roleAudit.items[0].entityId -ne $createdAnalyst.id -or $roleAudit.items[0].evidence -ne 'Sales') { throw 'Role change audit event was not recorded.' }
        $disabledAudit = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/audit/events/paged?search=AccountDisabled' -Headers $headers -WebSession $session
        if ($disabledAudit.total -ne 1 -or $disabledAudit.items[0].entityId -ne $createdAnalyst.id) { throw 'Disabled-account audit is missing or rejected action was recorded.' }
        $null = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $analystLogin -SessionVariable salesSession
        $salesMe = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/auth/me' -WebSession $salesSession
        if ('Sales' -notin @($salesMe.roles)) { throw 'Changed role was not applied.' }
        $contactConnection = [System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
        try {
            $contactConnection.Open()
            $contactCommand = $contactConnection.CreateCommand()
            $contactCommand.CommandText = "INSERT INTO [Contacts] ([Id],[OrganizationId],[Name],[BusinessPhone],[Position],[DoNotContact],[CreatedAt]) SELECT NEWID(),[OrganizationId],[Name],[BusinessPhone],[Position],[DoNotContact],[CreatedAt] FROM [Contacts] WHERE [Id]=@id"
            [void]$contactCommand.Parameters.Add('@id', [System.Data.SqlDbType]::UniqueIdentifier)
            $contactCommand.Parameters['@id'].Value = [guid]$createdContact.id
            for ($i = 0; $i -lt 100; $i++) { [void]$contactCommand.ExecuteNonQuery() }
        } finally { $contactConnection.Dispose() }
        $lastContactPage = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/lists/contacts?page=6&pageSize=20&search=Integration' -Headers $headers -WebSession $session
        if ($lastContactPage.total -ne 101 -or @($lastContactPage.items).Count -ne 1) { throw 'Contact paging failed beyond 100 records.' }
        $cookie = $session.Cookies.GetCookies([uri]'http://127.0.0.1:5109')['ellam_access']
        $staleSession = [Microsoft.PowerShell.Commands.WebRequestSession]::new()
        $staleSession.Cookies.Add([uri]'http://127.0.0.1:5109', [System.Net.Cookie]::new('ellam_access', $cookie.Value, '/'))
        $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/auth/logout' -Method Post -Headers $headers -WebSession $session -UseBasicParsing
        $revoked = $false
        try { $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/auth/me' -WebSession $staleSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 401) { $revoked = $true } }
        if (!$revoked) { throw 'The logged-out token remained valid.' }
        $null = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable ownerAgain
        $newPassword = 'Changed!' + [guid]::NewGuid().ToString('N') + 'A7'
        $change = @{ currentPassword = $env:Bootstrap__Password; newPassword = $newPassword } | ConvertTo-Json -Compress
        $null = Invoke-WebRequest 'http://127.0.0.1:5109/api/v1/auth/change-password' -Method Post -Headers $headers -WebSession $ownerAgain -ContentType 'application/json' -Body $change -UseBasicParsing
        $newLogin = @{ username = $env:Bootstrap__Username; password = $newPassword } | ConvertTo-Json -Compress
        $null = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $newLogin -SessionVariable afterPassword
        $passwordAudit = Invoke-RestMethod 'http://127.0.0.1:5109/api/v1/audit/events/paged?search=PasswordChanged' -Headers $headers -WebSession $afterPassword
        if ($passwordAudit.total -ne 1 -or $passwordAudit.items[0].entityId -ne $ownerInfo.id) { throw 'Password change audit event was not recorded.' }
        if (($passwordAudit | ConvertTo-Json -Depth 10) -like "*$newPassword*") { throw 'Password was included in audit data.' }
        # Use distinct loopback source addresses so the actual HTTP middleware,
        # rather than a mock partition selector, is exercised.
        function Send-LimitedLogin([string]$source, [int]$spoofedHeader) {
            $tcp = [System.Net.Sockets.TcpClient]::new()
            try {
                $tcp.Client.Bind([System.Net.IPEndPoint]::new([System.Net.IPAddress]::Parse($source), 0))
                $tcp.Connect('127.0.0.1', 5109)
                $stream = $tcp.GetStream(); $stream.ReadTimeout = 10000
                $bodyText = '{"username":"","password":""}'
                $requestText = "POST /api/v1/auth/login HTTP/1.1`r`nHost: 127.0.0.1:5109`r`nOrigin: http://localhost:3000`r`nX-Forwarded-For: 198.51.100.$spoofedHeader`r`nContent-Type: application/json`r`nContent-Length: $($bodyText.Length)`r`nConnection: close`r`n`r`n$bodyText"
                $bytes = [System.Text.Encoding]::ASCII.GetBytes($requestText)
                $stream.Write($bytes, 0, $bytes.Length)
                $reader = [System.IO.StreamReader]::new($stream)
                return $reader.ReadLine()
            } finally { $tcp.Dispose() }
        }
        $rateLimited = $false
        for ($i = 1; $i -le 11; $i++) {
            if ((Send-LimitedLogin '127.0.0.1' $i) -match '^HTTP/1\.1 429') { $rateLimited = $true }
        }
        if (!$rateLimited) { throw 'Repeated login requests bypassed the limit using spoofed forwarding headers.' }
        if ((Send-LimitedLogin '127.0.0.2' 1) -notmatch '^HTTP/1\.1 401') { throw 'A separate client was affected by another client rate limit.' }
        Write-Output 'Integration checks passed: login, product, organization, contact suppression, campaign review, source, opportunity pipeline, linked task transitions, roles, logout and password change.'
    } catch {
        # Never echo HTTP response bodies or headers, including diagnostic exceptions.
        if ($_.Exception -is [System.Net.WebException]) {
            $code = if ($_.Exception.Response) { [int]$_.Exception.Response.StatusCode } else { 0 }
            throw "Integration HTTP request failed at line $($_.InvocationInfo.ScriptLineNumber) (status $code)."
        }
        throw
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    if ($testDb -notmatch '^EllamIntegration_[a-f0-9]{32}$') { throw 'Unexpected test database name; refusing cleanup.' }
    $connection = [System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True;Connection Timeout=5")
    try { $connection.Open(); $command = $connection.CreateCommand(); $command.CommandText = "IF DB_ID(N'$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; $command.CommandTimeout = 30; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($path in @($logPath, $errPath)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path } }
    foreach ($name in $savedEnv.Keys) { [Environment]::SetEnvironmentVariable($name, $savedEnv[$name], 'Process') }
}
