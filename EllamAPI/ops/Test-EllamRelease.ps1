[CmdletBinding()]
param(
    [Parameter(Mandatory)] [string] $ApiDirectory,
    [Parameter(Mandatory)] [string] $UiDirectory,
    [uri] $ApiOrigin
)
$ErrorActionPreference = 'Stop'
$api = (Get-Item -LiteralPath $ApiDirectory -Force).FullName
$ui = (Get-Item -LiteralPath $UiDirectory -Force).FullName
foreach ($file in 'EllamAPI.dll','EllamAPI.runtimeconfig.json','EllamAPI.deps.json') {
    if (!(Test-Path -LiteralPath (Join-Path $api $file) -PathType Leaf)) { throw "API artifact missing $file" }
}
foreach ($file in 'package.json','.next/BUILD_ID','.next/routes-manifest.json') {
    if (!(Test-Path -LiteralPath (Join-Path $ui $file) -PathType Leaf)) { throw "Next.js artifact missing $file" }
}
$runtime = Get-Content -LiteralPath (Join-Path $api 'EllamAPI.runtimeconfig.json') -Raw | ConvertFrom-Json
if ($runtime.runtimeOptions.tfm -ne 'net10.0') { throw 'Expected API target net10.0.' }
$build = (Get-Content -LiteralPath (Join-Path $ui '.next/BUILD_ID') -Raw).Trim()
if ($build -notmatch '\A[a-z0-9_-]{1,128}\z') { throw 'Unexpected UI build id.' }
# The release directories must be materialized before checking. Never traverse junctions.
function Test-EllamReleaseTree([string]$Path) {
    if ((Get-Item -LiteralPath $Path -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) {
        throw 'Release contains a link or junction.'
    }
    foreach ($item in Get-ChildItem -LiteralPath $Path -Force) {
        if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Release contains a link or junction.' }
        if ($item.Name -match '^(\.env($|\.)|\.git$|\.npmrc$|secrets\.json$|appsettings\.Development\.json$)|\.(pfx|pem|key|bak|mdf|ldf|dpapi|log)$') {
            throw 'Restricted file or folder in release. Inspect build inputs.'
        }
        if ($item.PSIsContainer) { Test-EllamReleaseTree $item.FullName }
    }
}
Test-EllamReleaseTree $api
Test-EllamReleaseTree $ui
if ($ApiOrigin) {
    if (!$ApiOrigin.IsAbsoluteUri -or $ApiOrigin.Scheme -ne 'https' -or $ApiOrigin.UserInfo -or $ApiOrigin.Query -or
        $ApiOrigin.Fragment -or $ApiOrigin.AbsolutePath -ne '/') { throw 'Expected a direct HTTPS origin.' }
    foreach ($probe in 'live','ready') {
        $endpoint = [uri]::new($ApiOrigin,"/health/$probe")
        $response = Invoke-WebRequest -UseBasicParsing -Uri $endpoint -MaximumRedirection 0 -TimeoutSec 10
        $expected = if ($probe -eq 'live') { 'ok' } else { 'ready' }
        if ($response.StatusCode -ne 200 -or ($response.Content | ConvertFrom-Json).status -ne $expected) {
            throw "Health check failed for $probe"
        }
    }
}
[pscustomobject]@{
    Framework=$runtime.runtimeOptions.tfm
    ApiSha256=(Get-FileHash -LiteralPath (Join-Path $api 'EllamAPI.dll') -Algorithm SHA256).Hash
    UiBuildId=$build
    HealthChecked=[bool]$ApiOrigin
}
