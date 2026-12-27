#requires -Version 7
param([string]$Package)
$ErrorActionPreference='Stop'
if(!$Package){$Package=& "$PSScriptRoot/../build.ps1" -Portable | Select-Object -Last 1}
foreach($name in 'data','backups','restored','cache','usage','app/Slate.pdb'){
    if(Test-Path -LiteralPath "$Package/$name"){throw "Unexpected package entry: $name"}
}
foreach($name in 'PORTABLE.md','THIRD_PARTY_NOTICES.md','app/THIRD_PARTY_NOTICES.md','app/Slate.exe','slate.ps1'){
    if(!(Test-Path -LiteralPath "$Package/$name" -PathType Leaf)){throw "Missing $name"}
}
$version=([xml](Get-Content -LiteralPath "$PSScriptRoot/../src/Slate.csproj" -Raw)).Project.PropertyGroup.Version
foreach($binary in 'Slate.dll','Slate.exe'){
    $info=(Get-Item -LiteralPath "$Package/app/$binary").VersionInfo
    if(!$version -or $info.ProductName -ne 'AgentSlate' -or $info.ProductVersion -ne $version){
        throw "Unexpected product or version in $binary"
    }
}
foreach($document in 'LICENSE','THIRD_PARTY_NOTICES.md'){
    $expected=(Get-FileHash -LiteralPath "$PSScriptRoot/../$document").Hash
    foreach($folder in $Package,"$Package/app"){
        if((Get-FileHash -LiteralPath "$folder/$document").Hash -ne $expected){throw "Package mismatch: $folder/$document"}
    }
}
$base=Join-Path $env:TEMP ('SlatePortable-'+[guid]::NewGuid())
$src="$base/project"
$client="$base/installed client"
New-Item -ItemType Directory -Path $src,"$base/previous" | Out-Null
Copy-Item -LiteralPath $Package -Destination $client -Recurse
function Invoke-PortableCli {
    $out=& "$client/slate.ps1" --project $src @args
    if($LASTEXITCODE){throw "Failed: $args"}
    $out
}
git init -q -b main $src
if($LASTEXITCODE){throw 'Git fixture'}
'original' | Set-Content "$src/example.txt"
Invoke-PortableCli register $src | Out-Null
Invoke-PortableCli task begin Example example.txt | Out-Null
git -C $src add example.txt
if($LASTEXITCODE){throw 'Git index'}
$index=(Get-FileHash "$src/.git/index").Hash
'pending' | Set-Content "$src/example.txt"
foreach($name in 'app','slate.ps1','PORTABLE.md','LICENSE','THIRD_PARTY_NOTICES.md'){
    Move-Item -LiteralPath "$client/$name" -Destination "$base/previous"
    Copy-Item -LiteralPath "$Package/$name" -Destination $client -Recurse
}
$check=Invoke-PortableCli task list | ConvertFrom-Json
$state=Invoke-PortableCli status | ConvertFrom-Json
if($check.tasks[0].name -ne 'Example' -or $state.head -ne 'unborn' -or $state.files[0].code -ne 'AM' -or
   (Get-FileHash "$src/.git/index").Hash -ne $index -or
   (Get-Content "$src/example.txt") -ne 'pending'){throw 'Task, Git index or working changes lost'}
'PASS portable update retains task, index and working changes'

