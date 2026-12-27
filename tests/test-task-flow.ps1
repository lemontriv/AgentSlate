#requires -Version 7
param([string]$App="$PSScriptRoot/../app")
$ErrorActionPreference='Stop'
$base=Join-Path $env:TEMP ('SlateWorkflow-'+[guid]::NewGuid().ToString('N'))
$src="$base/project"
$cli="$base/client/slate.ps1"
New-Item -ItemType Directory -Path "$src/Code","$base/client" | Out-Null
Copy-Item $App "$base/client/app" -Recurse
Copy-Item "$PSScriptRoot/../slate.ps1" $cli
function Invoke-SlateTest {
    $result=& $cli --project $src @args
    if($LASTEXITCODE){throw "Failed: $args"}
    $result | ConvertFrom-Json
}
function Assert-Blocked {
    & $cli --project $src @args 2>$null | Out-Null
    if(!$LASTEXITCODE){throw "Expected refusal: $args"}
}
function Confirm-Slate($value,$label){
    if(!$value){throw $label}
    "PASS $label"
}
git init -q -b main $src
if($LASTEXITCODE){throw 'Git fixture'}
Invoke-SlateTest register $src | Out-Null
# While waiting for a peer, each session can still handle its own incoming work.
$previousThread,$previousSession=$env:CODEX_THREAD_ID,$env:SLATE_SESSION_ID
try {
    $env:SLATE_SESSION_ID=$null
    $left=[guid]::NewGuid().ToString()
    $right=[guid]::NewGuid().ToString()
    $env:CODEX_THREAD_ID=$left
    Invoke-SlateTest task begin Left left.txt | Out-Null
    $env:CODEX_THREAD_ID=$right
    Invoke-SlateTest task begin Right right.txt | Out-Null
    $toLeft=Invoke-SlateTest task request Right Left left.txt 'create left' --wait
    $env:CODEX_THREAD_ID=$left
    $toRight=Invoke-SlateTest task request Left Right right.txt 'create right' --wait
    $cycle=(Invoke-SlateTest task board).cycles[0]
    Confirm-Slate ($cycle.suggestions.Count -eq 2 -and $cycle.suggestions[0].id -eq $toLeft.id -and
        $cycle.suggestions[0].remaining -eq 0) 'mutual wait has a deterministic first step'
    Assert-Blocked task reply Right $toRight.id done
    $step=Invoke-SlateTest task resolve $toLeft.id
    Confirm-Slate ($step.canAct -and $step.step.action -eq 'fix') 'receiver can act while waiting'
    Invoke-SlateTest task reply Left $toLeft.id fix | Out-Null
    Confirm-Slate ((Invoke-SlateTest task board).cycles.Count -eq 1) 'intent alone keeps the wait open'
    'left' | Set-Content "$src/left.txt"
    Confirm-Slate ((Get-Content "$src/left.txt") -eq 'left') 'left change verified'
    Invoke-SlateTest task reply Left $toLeft.id done 'left created' | Out-Null
    $env:CODEX_THREAD_ID=$right
    $mail=(Invoke-SlateTest task inbox Right).mail
    Confirm-Slate ((Invoke-SlateTest task board).cycles.Count -eq 0 -and $mail.waiting -eq 0 -and
        $mail.incoming -eq 1) 'break cycle without dropping the other request'
    'right' | Set-Content "$src/right.txt"
    Confirm-Slate ((Get-Content "$src/right.txt") -eq 'right') 'right change verified'
    Invoke-SlateTest task reply Right $toRight.id done 'right created' | Out-Null
    $env:CODEX_THREAD_ID=$left
    Confirm-Slate ((Invoke-SlateTest task inbox Left).mail.waiting -eq 0) 'both sessions unblocked'
} finally {
    $env:CODEX_THREAD_ID,$env:SLATE_SESSION_ID=$previousThread,$previousSession
    if([IO.Path]::GetDirectoryName($base) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and
       [IO.Path]::GetFileName($base).StartsWith('SlateWorkflow-')){
        Remove-Item -LiteralPath $base -Recurse -Force
    }
}
'PASS agent coordination via launcher'

