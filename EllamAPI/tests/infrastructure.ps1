param([switch]$LocalDB)
$ErrorActionPreference='Stop'
$server=if($LocalDB){'(localdb)\MSSQLLocalDB'}else{'localhost'}
$database='EllamMonitor_'+[guid]::NewGuid().ToString('N')
$api=Join-Path (Split-Path -Parent $PSScriptRoot) 'EllamAPI'
$framework=([xml](Get-Content -Raw (Join-Path $api 'EllamAPI.csproj'))).Project.PropertyGroup.TargetFramework
$dll="bin\Release\$framework\EllamAPI.dll"
$targets=@('http://127.0.0.1:5187','http://127.0.0.1:5188')
$processes=@()
$logs=@()
$vars=@{
    ConnectionStrings__Ellam="Server=$server;Database=$database;Integrated Security=True;TrustServerCertificate=True"
    Jwt__Key=[guid]::NewGuid().ToString('N')+[guid]::NewGuid().ToString('N')
    ASPNETCORE_ENVIRONMENT='Development'
    Authentication__SharedLoginLimit='true'
    Bootstrap__Username='monitor-owner'
    Bootstrap__Password='Test9!'+[guid]::NewGuid().ToString('N')
    Frontend__Origin='http://localhost:3000'
}
$old=@{}
foreach($key in $vars.Keys){$old[$key]=[Environment]::GetEnvironmentVariable($key,'Process')}
function Expect-Status([int]$status,[scriptblock]$action) {
    try { $null=& $action } catch { if($_.Exception.Response -and [int]$_.Exception.Response.StatusCode -eq $status){return}; throw }
    throw "Expected response $status"
}
try {
    foreach($key in $vars.Keys){[Environment]::SetEnvironmentVariable($key,$vars[$key],'Process')}
    Push-Location $api
    try {
        & dotnet $dll --initialize
        if($LASTEXITCODE){throw 'Initialization failed'}
    } finally {Pop-Location}
    $sql=[System.Data.SqlClient.SqlConnection]::new($vars.ConnectionStrings__Ellam)
    $sql.Open()
    $cmd=$sql.CreateCommand()
    $cmd.CommandText=@"
INSERT QueuedJobs(Id,Kind,IdempotencyKey,Payload,Status,Attempts,AvailableAt,CreatedAt,LeaseSafeToRetry)
VALUES(NEWID(),'monitor-test','fixture','PRIVATE_FAKE_PAYLOAD',4,1,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET(),0)
"@
    [void]$cmd.ExecuteNonQuery()
    foreach($url in $targets){
        $prefix=Join-Path $env:TEMP "$database-$($processes.Count)"
        $logs+=@("$prefix.out","$prefix.err")
        $processes+=Start-Process dotnet -ArgumentList @($dll,'--urls',$url) -WorkingDirectory $api -PassThru -WindowStyle Hidden -RedirectStandardOutput "$prefix.out" -RedirectStandardError "$prefix.err"
        $ready=$false
        for($i=0;$i -lt 80;$i++){
            try {if((Invoke-RestMethod "$url/health/ready" -TimeoutSec 2).status -eq 'ready'){$ready=$true;break}}catch{Start-Sleep -Milliseconds 250}
        }
        if(!$ready){throw 'API not ready'}
    }
    $base=$targets[0]
    $headers=@{Origin=$vars.Frontend__Origin}
    $credentials=@{username=$vars.Bootstrap__Username;password=$vars.Bootstrap__Password}|ConvertTo-Json
    $endpoint="$base/api/v1/operations/metrics"
    Expect-Status 401 {Invoke-WebRequest $endpoint -UseBasicParsing}
    $null=Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType application/json -Body $credentials -SessionVariable owner
    $response=Invoke-WebRequest "$($endpoint)?probe=PRIVATE_FAKE_QUERY" -WebSession $owner -UseBasicParsing
    $snapshot=$response.Content|ConvertFrom-Json
    if($snapshot.alerts -notcontains 'REVIEW_REQUIRED' -or $snapshot.queue.review -ne 1 -or $snapshot.http.rejected -lt 1 -or !$snapshot.workers.Count -or $response.Content.Contains('PRIVATE_FAKE')){throw 'Wrong or unsafe snapshot'}
    $role=@{username='monitor-sales';password=$vars.Bootstrap__Password;role='Sales'}|ConvertTo-Json
    $null=Invoke-RestMethod "$base/api/v1/users" -WebSession $owner -Method Post -Headers $headers -ContentType application/json -Body $role
    $null=Invoke-RestMethod "$base/api/v1/auth/login" -Method Post -Headers $headers -ContentType application/json -Body $role -SessionVariable sales
    Expect-Status 403 {Invoke-WebRequest $endpoint -WebSession $sales -UseBasicParsing}
    $attempt=@{username='missing-user';password='PRIVATE_FAKE_PASSWORD'}|ConvertTo-Json
    foreach($i in 1..8){
        $peer=$targets[$i%2]
        Expect-Status 401 {Invoke-WebRequest "$peer/api/v1/auth/login" -UseBasicParsing -Method Post -Headers $headers -Body $attempt -ContentType application/json}
    }
    $peer=$targets[1]
    Expect-Status 429 {Invoke-WebRequest "$peer/api/v1/auth/login" -UseBasicParsing -Method Post -Headers $headers -Body $attempt -ContentType application/json}
    $cmd.CommandText="UPDATE LoginLimits SET ResetAt=DATEADD(second,-1,SYSDATETIMEOFFSET())"
    [void]$cmd.ExecuteNonQuery()
    Expect-Status 401 {Invoke-WebRequest "$peer/api/v1/auth/login" -UseBasicParsing -Method Post -Headers $headers -Body $attempt -ContentType application/json}
    if(Select-String -LiteralPath $logs -SimpleMatch -Pattern @('PRIVATE_FAKE',$vars.Bootstrap__Password,$vars.Jwt__Key) -Quiet){throw 'Sensitive fixture appeared in log'}
    Write-Output 'Two API instances passed shared login quota, reset, role access, metrics, queue alert and log privacy checks.'
} finally {
    if($sql){$sql.Dispose()}
    foreach($process in $processes){if(!$process.HasExited){Stop-Process -Id $process.Id -Force; $process.WaitForExit()}}
    foreach($key in $old.Keys){[Environment]::SetEnvironmentVariable($key,$old[$key],'Process')}
    if($database -notmatch '^EllamMonitor_[0-9a-f]{32}$'){throw 'Invalid database'}
    $master=[System.Data.SqlClient.SqlConnection]::new("Server=$server;Database=master;Integrated Security=True;TrustServerCertificate=True")
    try{
        $master.Open()
        $cmd=$master.CreateCommand()
        $cmd.CommandText="IF DB_ID('$database') IS NOT NULL BEGIN ALTER DATABASE [$database] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [$database]; END"
        [void]$cmd.ExecuteNonQuery()
    }finally{$master.Dispose()}
    foreach($file in $logs){if(Test-Path -LiteralPath $file){Remove-Item -LiteralPath $file}}
}
