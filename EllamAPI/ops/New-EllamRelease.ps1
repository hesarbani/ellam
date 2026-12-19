[CmdletBinding()]
param([Parameter(Mandatory)][string]$Destination)
$ErrorActionPreference='Stop'
$root=Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$web=Join-Path $root 'Ellam'
$project=Join-Path $root 'EllamAPI/EllamAPI/EllamAPI.csproj'
$target=[IO.Path]::GetFullPath($Destination)
if(Test-Path -LiteralPath $target){throw 'Choose a new release directory. Existing files are never replaced.'}
if($target.StartsWith($root.TrimEnd('\')+'\',[StringComparison]::OrdinalIgnoreCase)){throw 'Build releases outside the source tree.'}
$api=Join-Path $target 'EllamAPI'
$ui=Join-Path $target 'Ellam'
$next=Join-Path $ui '.next'
$agents=Join-Path $target 'agents/ellam_agents'
if(!(Test-Path -LiteralPath "$web/.next/BUILD_ID")){throw 'Build the UI before staging a release.'}
function Copy-EllamArtifact([string]$Source,[string]$To) {
    $item=Get-Item -LiteralPath $Source -Force
    if($item.Attributes -band [IO.FileAttributes]::ReparsePoint){throw 'Links in build artifacts are not supported.'}
    if($item.PSIsContainer){
        [void][IO.Directory]::CreateDirectory($To)
        foreach($child in Get-ChildItem -LiteralPath $Source -Force){
            Copy-EllamArtifact $child.FullName (Join-Path $To $child.Name)
        }
    } else { [IO.File]::Copy($item.FullName,$To,$false) }
}
[void](New-Item -ItemType Directory -Path $target)
[void][IO.Directory]::CreateDirectory($next)
[void][IO.Directory]::CreateDirectory($agents)
& dotnet publish $project -c Release -p:UseAppHost=false -o $api --no-restore -v:q
if($LASTEXITCODE){throw 'API publish failed.'}
foreach($file in 'package.json','package-lock.json','next.config.ts','public'){
    Copy-EllamArtifact "$web/$file" "$ui/$file"
}
foreach($item in Get-ChildItem -LiteralPath "$web/.next" -Force){
    if($item.Name -in 'static','server','BUILD_ID' -or (!$item.PSIsContainer -and $item.Extension -eq '.json')){
        Copy-EllamArtifact $item.FullName (Join-Path $next $item.Name)
    }
}
foreach($file in Get-ChildItem -LiteralPath "$root/EllamAPI/agents/ellam_agents" -Filter '*.py' -File){
    Copy-EllamArtifact $file.FullName (Join-Path $agents $file.Name)
}
Copy-EllamArtifact "$root/EllamAPI/agents/requirements-browser.txt" "$target/agents/requirements-browser.txt"
& "$PSScriptRoot/Test-EllamRelease.ps1" -ApiDirectory $api -UiDirectory $ui
$files = Get-ChildItem -LiteralPath $target -Recurse -File -Force | Sort-Object FullName
$files | ForEach-Object {
    [pscustomobject]@{File=$_.FullName.Substring($target.Length+1); SHA256=(Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash}
} | Export-Csv -NoTypeInformation -Encoding UTF8 -LiteralPath "$target/SHA256.csv"
Write-Output "Staged $target"
