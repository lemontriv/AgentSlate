#requires -Version 7
param([string]$App="$PSScriptRoot/../app")
$ErrorActionPreference='Stop'
$base=Join-Path $env:TEMP ('SlateSession-'+[guid]::NewGuid())
$src="$base/project"
New-Item -ItemType Directory -Path $src,"$base/client" | Out-Null
Copy-Item -LiteralPath $App -Destination "$base/client/app" -Recurse
$exe="$base/client/app/Slate.dll"
function Invoke-SessionCli {
    $out=& dotnet $exe --cli --project $src @args
    if($LASTEXITCODE){throw "Failed: $args"}
    $out | ConvertFrom-Json
}
function Assert-OtherSession {
    $task=(Invoke-SessionCli task board).tasks | Where-Object name -eq A
    if(!$task.managed -or $task.canAct){throw 'Owner mismatch'}
    & dotnet $exe --cli --project $src task progress A ready wrong 2>$null | Out-Null
    if(!$LASTEXITCODE){throw 'Unexpected progress update'}
}
$prior=$env:SLATE_SESSION_ID
$thread=$env:CODEX_THREAD_ID
try {
    $owner=[guid]::NewGuid().ToString()
    $env:CODEX_THREAD_ID=$null
    $env:SLATE_SESSION_ID=$owner
    git init -q -b main $src
    if($LASTEXITCODE){throw 'Git fixture'}
    Invoke-SessionCli register $src | Out-Null
    Invoke-SessionCli task begin A a.txt | Out-Null
    Invoke-SessionCli task progress A editing first | Out-Null
    $env:SLATE_SESSION_ID=[guid]::NewGuid().ToString()
    Assert-OtherSession
    $env:SLATE_SESSION_ID=$null
    Assert-OtherSession
    $env:CODEX_THREAD_ID=$owner
    Assert-OtherSession
    Invoke-SessionCli task begin B b.txt | Out-Null
    $env:SLATE_SESSION_ID=$owner.ToUpperInvariant()
    Invoke-SessionCli task progress A verifying resumed | Out-Null
    foreach($invalid in 'bad-id',[guid]::Empty.ToString()){
        $env:SLATE_SESSION_ID=$invalid
        $result=& dotnet $exe --cli --error-json --project $src task progress B ready wrong 2>&1
        if($LASTEXITCODE -ne 1 -or ($result.ToString() | ConvertFrom-Json).code -ne 'invalid_argument'){
            throw 'Invalid session must fail before Codex fallback'
        }
    }
    $env:SLATE_SESSION_ID=$null
    Invoke-SessionCli task progress B verifying resumed | Out-Null
    'PASS session ownership, validation, resume and Codex fallback'
} finally {
    $env:SLATE_SESSION_ID=$prior
    $env:CODEX_THREAD_ID=$thread
}

