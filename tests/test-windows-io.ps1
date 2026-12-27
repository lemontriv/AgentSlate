#requires -Version 7
# Native sharing modes are necessary to exercise the Windows replace and locking paths.
$ErrorActionPreference='Stop'
$root=[IO.Directory]::CreateTempSubdirectory('SlateNative-').FullName
$client=Join-Path $root 'client'
$project=Join-Path $root 'project'
$scratch=Join-Path $root 'scratch'
$oldTemp,$oldTmp,$oldLang=$env:TEMP,$env:TMP,$env:SLATE_LANG
function Invoke-FixtureCommand([string[]]$Arguments,[int]$Expected=0) {
    $output=& dotnet "$client/app/Slate.dll" --cli --project $project @Arguments 2> "$root/stderr.txt"
    if($LASTEXITCODE -ne $Expected){throw "Unexpected exit $LASTEXITCODE for $Arguments $(Get-Content "$root/stderr.txt")"}
    if($output){$output | ConvertFrom-Json}
}
function Set-OldTimestamp([string]$File) {
    if(![IO.File]::Exists($File)){throw "Missing fixture file $File"}
    [IO.File]::SetLastWriteTimeUtc($File,[datetime]::UtcNow.AddDays(-9))
}
try {
    New-Item -ItemType Directory -Path $client,$scratch,"$project/Docs","$project/Other" | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot/../app" -Destination $client -Recurse
    $env:TEMP=$env:TMP=$scratch
    $env:SLATE_LANG='en'
    git init -q -b main $project
    if($LASTEXITCODE){throw 'Git fixture'}
    $repo=(Invoke-FixtureCommand @('register',$project)).repo
    $a='Docs/readme.md'
    $b='잠긴 파일.txt'
    'current' | Set-Content "$project/$a"
    'pending' | Set-Content "$project/$b"
    $exclusive=[IO.File]::Open("$project/$b",'Open','ReadWrite','None')
    try {
        $partial=Invoke-FixtureCommand @('status',$a,$b) 2
        if($partial.complete -or $partial.fingerprint -or $partial.files[0].path -ne $a -or
           $partial.notes[0].state -ne 'locked'){throw 'Locked status must not issue a fingerprint'}
        Invoke-FixtureCommand @('--error-json','review',$a,$b) 1 | Out-Null
        $errorInfo=Get-Content "$root/stderr.txt" -Raw | ConvertFrom-Json
        if($errorInfo.code -ne 'locked' -or !$errorInfo.retryable){throw 'Expected retryable lock'}
    } finally { $exclusive.Dispose() }
    'PASS partial locked status and retryable review'
    $draft=Invoke-FixtureCommand @('optimistic','prepare',$a)
    'first attempt' | Set-Content $draft.prepared
    $apply=@('optimistic','apply',$a,'--from',$draft.prepared)
    $held=[IO.File]::OpenRead("$project/$a")
    try { Invoke-FixtureCommand $apply 1 | Out-Null } finally { $held.Dispose() }
    if((Get-Content "$project/$a") -ne 'current'){throw 'Locked edit changed source'}
    if(!(Invoke-FixtureCommand $apply).changed){throw 'Retry after release failed'}
    if(Get-ChildItem "$project/Docs" -Force -Filter '.slate-*'){throw 'Staging leak'}
    'PASS delayed edit retry'

    $copy=Invoke-FixtureCommand @('edit','prepare',$b)
    if([IO.Path]::GetDirectoryName($copy.prepared) -ne $scratch){throw 'Unexpected TEMP'}
    $folders=@(Get-ChildItem -LiteralPath "$scratch/Slate-Edits" -Directory)
    if($folders.Count -ne 1){throw 'Expected a single cleanup index'}
    $index=$folders[0].FullName
    foreach($item in $copy.prepared,$copy.baseline,"$index/$([IO.Path]::GetFileName($copy.prepared)).json","$index/last-scan"){
        Set-OldTimestamp $item
    }
    $held=[IO.File]::OpenRead($copy.baseline)
    try {
        Invoke-FixtureCommand @('status',$b) | Out-Null
        if(!(Test-Path $copy.prepared) -or !(Test-Path $copy.baseline)){throw 'Locked pair partially deleted'}
    } finally { $held.Dispose() }
    Set-OldTimestamp "$index/last-scan"
    Invoke-FixtureCommand @('status',$b) | Out-Null
    if((Test-Path $copy.prepared) -or (Test-Path $copy.baseline)){throw 'Expired unlocked pair retained'}
    'PASS locked pair retention and cleanup on next scan'
} finally {
    $env:TEMP,$env:TMP,$env:SLATE_LANG=$oldTemp,$oldTmp,$oldLang
    if([IO.Path]::GetDirectoryName($root) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
       [IO.Path]::GetFileName($root).StartsWith('SlateNative-')){
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}

