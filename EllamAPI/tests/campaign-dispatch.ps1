# Child of campaign-content-review.ps1. No positive real delivery request is made.
param([string]$Database,[guid]$ChannelId,[int]$Revision,[string]$Endpoint)
if ($Database -notmatch '^EllamContentReview_[0-9a-f]{32}$') { throw 'Expected temporary database.' }
$connection=[System.Data.SqlClient.SqlConnection]::new($env:ConnectionStrings__Ellam)
function Expect-Error($code,$path,$data) {
    try { $null=Invoke-ProductCheck "$Endpoint/$path" Post $data }
    catch { if ([int]$_.Exception.Response.StatusCode -eq $code) {return}; throw }
    throw "Expected $code for $path"
}
function Get-Result($path) { Invoke-RestMethod "$Endpoint/$path" -Headers $headers -WebSession $session }
try {
    $connection.Open()
    if ($connection.Database -ne $Database) {throw 'Wrong test database'}
    $cmd=$connection.CreateCommand()
    $one=[guid]::NewGuid(); $two=[guid]::NewGuid(); $blocked=[guid]::NewGuid()
    $cmd.CommandText=@"
INSERT Contacts(Id,Name,BusinessPhone,Position,DoNotContact,CreatedAt)
VALUES ('$one','Fixture A','09000000000','',0,SYSDATETIMEOFFSET()),
       ('$two','Fixture B','09000000001','',0,SYSDATETIMEOFFSET()),
       ('$blocked','Fixture C','09000000002','',1,SYSDATETIMEOFFSET());
INSERT ContactPermissions(Id,ContactId,Channel,Purpose,Decision,Evidence,ActorId,RecordedAt)
SELECT NEWID(),Id,0,'fixture',0,'Test only','fixture',DATEADD(day,-1,SYSDATETIMEOFFSET()) FROM Contacts;
INSERT CommunicationChannels(Id,Name,Type,Direction,Status,Notes,Revision,CreatedAt,UpdatedAt,DailyLimit,IntervalSeconds)
VALUES ('$ChannelId','Fixture SMS','Sms','Outbound','Active','',1,SYSDATETIMEOFFSET(),SYSDATETIMEOFFSET(),10,5);
"@
    [void]$cmd.ExecuteNonQuery()
    $list=Get-Result 'audience?page=1&search=Fixture'
    if (!$list.reviewed -or $list.total -ne 3 -or @($list.items | Where-Object eligible).Count -ne 2 -or $list.channels.Count -ne 1) {throw "Audience eligibility or channel failed: $($list | ConvertTo-Json -Depth 3)"}
    $batch=@{confirmation='SANDBOX_ONLY';revision=$Revision;contactIds=@("$one","$blocked");scheduledAt=[DateTimeOffset]::UtcNow.AddDays(10).ToString('o')}
    Expect-Error 400 'sandbox-send' $batch
    $batch.scheduledAt=[DateTimeOffset]::UtcNow.AddHours(1).ToString('o')
    $queued=Invoke-ProductCheck "$Endpoint/sandbox-send" Post $batch
    if ($queued.queued -ne 1 -or $queued.blocked -ne 1) {throw 'Queue membership failed'}
    $repeat=Invoke-ProductCheck "$Endpoint/sandbox-send" Post $batch
    if ($repeat.skippedAsDuplicate -ne 1) {throw 'Replayed queue request'}
    if ((Get-Result 'delivery-status').phase -ne 'Scheduled') {throw 'Expected scheduled campaign'}
    foreach($action in @('pause','resume','cancel')){
        $control=Invoke-ProductCheck "$Endpoint/sandbox-control" Post @{revision=$Revision;action=$action}
        $expectedPhase=@{pause='Paused';resume='Scheduled';cancel='Cancelled'}
        if ((Get-Result 'delivery-status').phase -ne $expectedPhase[$action]) {throw "Phase differs from $action"}
        if ($control.changed -ne 1) {throw "Control failed $action"}
    }
    if ((Get-Result 'delivery-status?status=Cancelled').total -ne 1) {throw 'Cancellation missing'}
    $batch.Remove('scheduledAt'); $batch.contactIds=@("$two")
    $null=Invoke-ProductCheck "$Endpoint/sandbox-send" Post $batch
    for ($i=0;$i -lt 50;$i++) {
        $delivery=Get-Result 'delivery-status?status=SandboxAccepted'
        if ($delivery.total -eq 1) {break}
        Start-Sleep -Milliseconds 250
    }
    if ($delivery.total -ne 1) {throw "Sandbox job not processed: $((Get-Result 'delivery-status') | ConvertTo-Json -Depth 3)"}
    $prepare=@{revision=$Revision;channelId=$ChannelId;contactIds=@("$one","$two")}
    Expect-Error 409 'prepare-sms' $prepare
    if ((Get-Result 'sms-drafts?page=1').total -ne 0) {throw 'Partial over-budget batch'}
    $prepare.contactIds=@("$one")
    $receipt=Invoke-ProductCheck "$Endpoint/prepare-sms" Post $prepare
    if($receipt.prepared -ne 1 -or $receipt.estimatedCost -ne 65){throw 'Draft cost incorrect'}
    Expect-Error 409 'prepare-sms' $prepare
    $drafts=Get-Result 'sms-drafts?page=1'
    if ($drafts.total -ne 1 -or !$drafts.items[0].canSend) {throw 'Missing prepared draft'}
    $msg=$drafts.items[0].id
    Expect-Error 400 "sms-drafts/$msg/confirm" @{revision=$Revision;confirmation='NO'}
    $cmd.CommandText="UPDATE Contacts SET DoNotContact=1 WHERE Id='$one'"
    [void]$cmd.ExecuteNonQuery()
    Expect-Error 409 "sms-drafts/$msg/confirm" @{revision=$Revision;confirmation='SEND_SMS'}
    $null=Invoke-ProductCheck "$Endpoint/sms-drafts/$msg/cancel" Post @{revision=$Revision}
    if ((Get-Result 'sms-drafts?page=1').items[0].status -ne 'Closed') {throw 'Draft cancellation failed'}
    $cmd.CommandText="SELECT COUNT(*) FROM CampaignSmsReservations WHERE ReservedAt IS NOT NULL"
    if ($cmd.ExecuteScalar() -ne 0) {throw 'Unexpected external reservation'}
    Write-Output 'Campaign schedule, duplicate, controls, worker, consent, budget, cancellation and draft checks passed.'
} finally { $connection.Dispose() }
