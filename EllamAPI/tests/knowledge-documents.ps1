$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$api = Join-Path $root 'EllamAPI'
$testDb = 'EllamKnowledgeDoc_' + [guid]::NewGuid().ToString('N')
$log = Join-Path $env:TEMP ($testDb + '.out.log')
$err = Join-Path $env:TEMP ($testDb + '.err.log')
$process = $null
$saved = @{}
foreach ($name in @('ConnectionStrings__Ellam','Jwt__Key','ASPNETCORE_ENVIRONMENT','Bootstrap__Username','Bootstrap__Password','Logging__LogLevel__Default')) { $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process') }
try {
    $env:ConnectionStrings__Ellam = "Server=localhost;Database=$testDb;Trusted_Connection=True;TrustServerCertificate=True"
    $env:Jwt__Key = [guid]::NewGuid().ToString('N') + [guid]::NewGuid().ToString('N')
    $env:ASPNETCORE_ENVIRONMENT = 'Development'
    $env:Bootstrap__Username = 'test-owner'
    $env:Bootstrap__Password = 'Test!' + [guid]::NewGuid().ToString('N') + 'A9'
    $env:Logging__LogLevel__Default = 'Warning'
    Push-Location $api
    try {
        & dotnet run --no-build --no-launch-profile -- --initialize *> $null
        if ($LASTEXITCODE -ne 0) { throw 'Database initialization failed.' }
        $process = Start-Process dotnet -ArgumentList @('bin\Debug\net9.0\EllamAPI.dll','--urls','http://127.0.0.1:5169') -WorkingDirectory $api -WindowStyle Hidden -PassThru -RedirectStandardOutput $log -RedirectStandardError $err
        $ready = $false
        for ($i=0; $i -lt 40; $i++) { try { if ((Invoke-WebRequest 'http://127.0.0.1:5169/health/ready' -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { $ready=$true; break } } catch { Start-Sleep -Milliseconds 250 } }
        if (!$ready) { throw 'API not ready.' }
        $headers=@{Origin='http://localhost:3000'}
        $login=@{username=$env:Bootstrap__Username;password=$env:Bootstrap__Password} | ConvertTo-Json -Compress
        $null=Invoke-RestMethod 'http://127.0.0.1:5169/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $login -SessionVariable session
        $analyst=@{username='test-analyst';password=$env:Bootstrap__Password;role='Analyst'} | ConvertTo-Json -Compress
        $null=Invoke-RestMethod 'http://127.0.0.1:5169/api/v1/users' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $analyst
        $analystLogin=@{username='test-analyst';password=$env:Bootstrap__Password} | ConvertTo-Json -Compress
        $null=Invoke-RestMethod 'http://127.0.0.1:5169/api/v1/auth/login' -Method Post -Headers $headers -ContentType 'application/json' -Body $analystLogin -SessionVariable analystSession
        $product=@{name='Knowledge fixture';kind='Digital';description='Test';pricingRule=''} | ConvertTo-Json -Compress
        $created=Invoke-RestMethod 'http://127.0.0.1:5169/api/v1/products/' -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $product
        $base="http://127.0.0.1:5169/api/v1/products/$($created.id)/documents"
        $body=@{title='Fixture';content='First version'} | ConvertTo-Json -Compress
        $document=Invoke-RestMethod "$base/" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $body
        if ($document.status -ne 'Draft' -or $document.revision -ne 1) { throw 'New document is not draft.' }
        $approve=@{revision=1} | ConvertTo-Json -Compress
        $approved=Invoke-RestMethod "$base/$($document.id)/approve" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $approve
        if ($approved.status -ne 'Approved' -or $approved.revision -ne 2) { throw 'Approval failed.' }
        $search=Invoke-RestMethod "$base/search?query=First&page=1&pageSize=5" -Headers $headers -WebSession $session
        if ($search.total -ne 1 -or $search.items[0].revision -ne 2) { throw 'Approved document chunk was not searchable.' }
        $edit=@{title='Fixture';content='Second version';revision=2} | ConvertTo-Json -Compress
        $updated=Invoke-RestMethod "$base/$($document.id)" -Method Put -Headers $headers -WebSession $session -ContentType 'application/json' -Body $edit
        if ($updated.status -ne 'Draft' -or $updated.revision -ne 3) { throw 'Edit did not return document to draft.' }
        $search=Invoke-RestMethod "$base/search?query=First&page=1&pageSize=5" -Headers $headers -WebSession $session
        if ($search.total -ne 0) { throw 'Outdated approved version is still searchable after editing.' }
        $rejected=$false
        try { $null=Invoke-WebRequest "$base/$($document.id)/approve" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $approve -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 409) { $rejected=$true } else { throw } }
        if (!$rejected) { throw 'Stale approval was accepted.' }
        $history=Invoke-RestMethod "$base/$($document.id)/versions?page=1&pageSize=10" -Headers $headers -WebSession $session
        if ($history.total -ne 3 -or $history.items[1].content -ne 'First version' -or $history.items[1].status -ne 'Approved') { throw 'Version history incorrect.' }
        $list=Invoke-RestMethod "$base/?page=1&pageSize=1" -Headers $headers -WebSession $session
        if ($list.total -ne 1 -or $list.items[0].id -ne $document.id) { throw 'Document listing failed.' }
        Add-Type -AssemblyName System.Net.Http
        Add-Type -AssemblyName System.IO.Compression
        $handler=[System.Net.Http.HttpClientHandler]::new(); $handler.UseProxy=$false; $handler.CookieContainer=$session.Cookies
        $client=[System.Net.Http.HttpClient]::new($handler); $client.DefaultRequestHeaders.Add('Origin','http://localhost:3000')
        $fileBase="http://127.0.0.1:5169/api/v1/products/$($created.id)/files"
        try {
            foreach ($extension in @('pdf','png','docx','xlsx')) {
                if ($extension -eq 'pdf') { $bytes=[Text.Encoding]::ASCII.GetBytes('%PDF-1.4 fixture') }
                elseif ($extension -eq 'png') { $bytes=[Convert]::FromBase64String('iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aYD8AAAAASUVORK5CYII=') }
                else {
                    $zipStream=[IO.MemoryStream]::new(); $archive=[IO.Compression.ZipArchive]::new($zipStream,[IO.Compression.ZipArchiveMode]::Create,$true)
                    foreach ($name in @('[Content_Types].xml', $(if ($extension -eq 'docx') { 'word/document.xml' } else { 'xl/workbook.xml' }))) { $entry=$archive.CreateEntry($name); $writer=[IO.StreamWriter]::new($entry.Open()); if ($name -eq 'word/document.xml') { $writer.Write('<w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body><w:p><w:r><w:t>Knowledge fixture text</w:t></w:r></w:p></w:body></w:document>') } else { $writer.Write('<test/>') }; $writer.Dispose() }
                    if ($extension -eq 'xlsx') { $entry=$archive.CreateEntry('xl/worksheets/sheet1.xml'); $writer=[IO.StreamWriter]::new($entry.Open()); $writer.Write('<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData><row r="1"><c r="A1" t="inlineStr"><is><t>Knowledge fixture text</t></is></c></row></sheetData></worksheet>'); $writer.Dispose() }
                    $archive.Dispose(); $bytes=$zipStream.ToArray(); $zipStream.Dispose()
                }
                $form=[Net.Http.MultipartFormDataContent]::new(); $form.Add([Net.Http.ByteArrayContent]::new($bytes),'file',"fixture.$extension")
                $response=$client.PostAsync("$fileBase/",$form).GetAwaiter().GetResult(); $form.Dispose()
                if ([int]$response.StatusCode -ne 200) { throw "Upload failed for $extension with $([int]$response.StatusCode)." }
                $uploaded=$response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
                if ($extension -in @('docx','xlsx')) {
                    $extracted=$client.PostAsync("$fileBase/$($uploaded.id)/extract",[Net.Http.StringContent]::new('')).GetAwaiter().GetResult()
                    if ([int]$extracted.StatusCode -ne 200) { throw "Extraction failed for $extension with $([int]$extracted.StatusCode)." }
                    $preview=$extracted.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
                    if ($preview.text -notmatch 'Knowledge fixture text') { throw "Extraction content incorrect for $extension." }
                    $draftBody=@{title="Extracted $extension";content=$preview.text} | ConvertTo-Json -Compress
                    $draft=$client.PostAsync("$fileBase/$($uploaded.id)/draft",[Net.Http.StringContent]::new($draftBody,[Text.Encoding]::UTF8,'application/json')).GetAwaiter().GetResult()
                    if ([int]$draft.StatusCode -ne 200) { throw "Draft creation failed for $extension." }
                    $draftData=$draft.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
                    if ($draftData.status -ne 'Draft') { throw 'Extraction became approved automatically.' }
                    $doc=Invoke-RestMethod "$base/$($draftData.id)" -Headers $headers -WebSession $session
                    if ($doc.sourceFileName -ne "fixture.$extension") { throw 'Source provenance missing.' }
                    $hidden=$false
                    try { $null=Invoke-WebRequest "$base/$($draftData.id)" -Headers $headers -WebSession $analystSession -UseBasicParsing } catch { if ($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq 404) { $hidden=$true } else { throw } }
                    if (!$hidden) { throw 'Restricted file-derived document was exposed to another role.' }
                    $before=Invoke-RestMethod "$base/search?query=Knowledge&page=1&pageSize=5" -Headers $headers -WebSession $session
                    $currentSearchCount=$before.total
                    $confirmBody=@{revision=1} | ConvertTo-Json -Compress
                    $null=Invoke-RestMethod "$base/$($draftData.id)/approve" -Method Post -Headers $headers -WebSession $session -ContentType 'application/json' -Body $confirmBody
                    $after=Invoke-RestMethod "$base/search?query=Knowledge&page=1&pageSize=5" -Headers $headers -WebSession $session
                    if ($after.total -ne ($currentSearchCount + 1)) { throw 'Approved extraction not searchable.' }
                    $hiddenSearch=Invoke-RestMethod "$base/search?query=Knowledge&page=1&pageSize=5" -Headers $headers -WebSession $analystSession
                    if ($hiddenSearch.total -ne 0) { throw 'Restricted file-derived text leaked via search.' }
                }
                $download=$client.GetAsync("$fileBase/$($uploaded.id)").GetAwaiter().GetResult()
                if ([int]$download.StatusCode -ne 200 -or $download.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult().Length -ne $bytes.Length) { throw "Download failed for $extension." }
                $deleted=$client.DeleteAsync("$fileBase/$($uploaded.id)").GetAwaiter().GetResult()
                if ([int]$deleted.StatusCode -ne 204) { throw "Delete failed for $extension." }
            }
            $form=[Net.Http.MultipartFormDataContent]::new(); $form.Add([Net.Http.ByteArrayContent]::new([Text.Encoding]::ASCII.GetBytes('invalid')),'file','bad.pdf')
            $response=$client.PostAsync("$fileBase/",$form).GetAwaiter().GetResult(); $form.Dispose()
            if ([int]$response.StatusCode -ne 400) { throw 'Invalid file was accepted.' }
        } finally { $client.Dispose(); $handler.Dispose() }
        Write-Output 'Knowledge document lifecycle and version checks passed.'
    } finally { Pop-Location }
} finally {
    if ($process -and !$process.HasExited) { Stop-Process -Id $process.Id -Force }
    $connection=[System.Data.SqlClient.SqlConnection]::new('Server=localhost;Database=master;Trusted_Connection=True;TrustServerCertificate=True')
    try { $connection.Open(); $command=$connection.CreateCommand(); $command.CommandText="IF DB_ID(N'$testDb') IS NOT NULL BEGIN ALTER DATABASE [$testDb] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$testDb]; END"; [void]$command.ExecuteNonQuery() } finally { $connection.Dispose() }
    foreach ($name in $saved.Keys) { [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process') }
    foreach ($path in @($log,$err)) { if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force } }
}
