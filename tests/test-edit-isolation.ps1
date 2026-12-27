#requires -Version 7
# Two installations can share TEMP without sweeping each other's edit copies.
param([string]$App="$PSScriptRoot/../app")
$ErrorActionPreference='Stop'
$root=[IO.Directory]::CreateTempSubdirectory('SlateIsolation-').FullName
$oldTmp,$oldTemp=$env:TMP,$env:TEMP
function Invoke-IsolatedClient($name) {
    $output=& dotnet "$root/$name/app/Slate.dll" --cli --project "$root/project-$name" @args
    if($LASTEXITCODE){throw "Client $name failed: $args"}
    $output | ConvertFrom-Json
}
try {
    $env:TEMP=$env:TMP=(New-Item -ItemType Directory -Path "$root/temp").FullName
    $parent=Join-Path $env:TEMP 'Slate-Edits'
    foreach($name in 'A','B'){
        New-Item -ItemType Directory -Path "$root/$name","$root/project-$name" | Out-Null
        Copy-Item -LiteralPath $App -Destination "$root/$name/app" -Recurse
        git init -q -b main "$root/project-$name"
        if($LASTEXITCODE){throw 'Git fixture'}
        'example' | Set-Content "$root/project-$name/note.txt"
        Invoke-IsolatedClient $name register "$root/project-$name" | Out-Null
    }
    $a=Invoke-IsolatedClient A optimistic prepare note.txt
    $first=@(Get-ChildItem -LiteralPath $parent -Directory)
    if($first.Count -ne 1){throw 'Missing installation index'}
    $b=Invoke-IsolatedClient B optimistic prepare note.txt
    $second=@(Get-ChildItem -LiteralPath $parent -Directory | Where-Object Name -ne $first[0].Name)
    if($second.Count -ne 1){throw 'Installations share an index'}
    $legacy=Invoke-IsolatedClient A optimistic prepare note.txt
    $marker=[IO.Path]::GetFileName($legacy.prepared)+'.json'
    Move-Item -LiteralPath (Join-Path $first[0].FullName $marker) -Destination $parent
    foreach($draft in $a,$b,$legacy){
        if([IO.Path]::GetDirectoryName($draft.prepared) -ne $env:TEMP){throw 'Unexpected draft path'}
        foreach($path in $draft.prepared,$draft.baseline){
            [IO.File]::SetLastWriteTimeUtc($path,[datetime]::UtcNow.AddDays(-9))
        }
    }
    Get-ChildItem -LiteralPath $parent -File -Recurse | ForEach-Object {
        $_.LastWriteTimeUtc=[datetime]::UtcNow.AddDays(-9)
    }
    Invoke-IsolatedClient B status --summary | Out-Null
    if((Test-Path $b.prepared) -or (Test-Path $b.baseline)){throw 'B missed own expired pair'}
    if(!(Test-Path $a.prepared) -or !(Test-Path $a.baseline)){throw 'B removed A draft'}
    Invoke-IsolatedClient A status --summary | Out-Null
    if((Test-Path $a.prepared) -or (Test-Path $a.baseline)){throw 'B delayed A sweep'}
    if(!(Test-Path $legacy.prepared) -or !(Test-Path $legacy.baseline)){throw 'Unscoped pair removed'}
    'PASS independent cleanup schedules and legacy draft preservation'
} finally {
    $env:TMP,$env:TEMP=$oldTmp,$oldTemp
    if([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
       [IO.Path]::GetFileName($root).StartsWith('SlateIsolation-')){
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}

