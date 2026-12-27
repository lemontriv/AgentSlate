#requires -Version 7
param([string]$App="$PSScriptRoot/../app")
$ErrorActionPreference='Stop'
$base=Join-Path $env:TEMP ('SlateLanguage-'+[guid]::NewGuid())
$src="$base/project"
New-Item -ItemType Directory -Path $src,"$base/client" | Out-Null
Copy-Item -LiteralPath $App -Destination "$base/client/app" -Recurse
Copy-Item -LiteralPath "$PSScriptRoot/../slate.ps1" -Destination "$base/client"
$cli="$base/client/slate.ps1"
$prior=$env:SLATE_LANG
try {
    $env:SLATE_LANG=$null
    if((& $cli status --help | Out-String) -notmatch '기본 JSON'){throw 'Korean default changed'}
    $env:SLATE_LANG='en'
    if((& $cli status --help | Out-String) -notmatch 'JSON by default'){throw 'English help missing'}
    if((& $cli --lang ko status --help | Out-String) -notmatch '기본 JSON'){throw 'Language override failed'}
    if($env:SLATE_LANG -ne 'en'){throw 'Leaked language override'}
    git init -q -b main $src
    if($LASTEXITCODE){throw 'Git fixture'}
    & $cli register $src | Out-Null
    if($LASTEXITCODE){throw 'Register failed'}
    $file='프로젝트 변경.txt'
    '사용자 내용' | Set-Content "$src/$file"
    foreach($lang in 'en','ko'){
        $line=& $cli --lang $lang --project $src status --compact
        $pattern=if($lang -eq 'en'){'Added'}else{'추가'}
        if($LASTEXITCODE -or ($line -join ' ') -notmatch $pattern){throw "Compact status: $lang"}
        $state=& $cli --lang $lang --project $src status | ConvertFrom-Json
        if($state.files[0].path -cne $file){throw 'File path translated'}
        $errorText=& $cli --lang $lang --project $src --error-json status --unknown 2>&1
        if($LASTEXITCODE -ne 1){throw 'Error exit code changed'}
        $detail=$errorText.ToString() | ConvertFrom-Json
        $pattern=if($lang -eq 'en'){'Unsupported option'}else{'지원하지 않는 옵션'}
        if($detail.code -ne 'invalid_argument' -or $detail.message -notmatch $pattern){throw "Error JSON: $lang"}
    }
    & $cli --lang ko help | Out-Null
    if($LASTEXITCODE -or $env:SLATE_LANG -ne 'en'){throw 'Help after failure'}
    $result=& $cli --lang en --project $src review $file | ConvertFrom-Json
    if($LASTEXITCODE -or $result.paths[0] -cne $file -or !$result.fingerprint){throw 'Git review'}
    'PASS language selection, error contract and user content'
} finally {
    $env:SLATE_LANG=$prior
}

