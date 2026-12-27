$ErrorActionPreference='Stop'
$cli=Join-Path $PSScriptRoot '../slate.ps1'
$missing=Join-Path $PSScriptRoot ([guid]::NewGuid().ToString())
foreach($language in 'ko','en'){
    $prefix=@('--lang',$language,'--project',$missing)
    $start=(& $cli @prefix guide) -join "`n"
    $marker=if($language -eq 'ko'){'고유'}else{'unique'}
    if($LASTEXITCODE -or $start -notmatch $marker -or $start -notmatch 'git status' -or $start -notmatch 'task begin NAME --expected-head HEAD'){throw 'Start guide'}
    $finish='task close NAME --expected-head HEAD'
        if($start -match 'task build|task request|task finish'){throw 'Unexpected detail in start guide'}
        $total=$start.Length
        $budget=if($language -eq 'ko'){1000}else{1500}
    $checks=@{edit='edit prepare FILE';build='task build NAME';resolve='task resolve ID';finish=$finish}
    foreach($topic in $checks.Keys){
        if(!$start.Contains("guide $topic")){throw "Unlisted topic $topic"}
        $page=(& $cli @prefix guide $topic) -join "`n"
        if($LASTEXITCODE -or !$page.Contains($checks[$topic]) -or $page.Length -gt 350){throw "Guide $topic"}
            $total+=$page.Length
    }
        if($total -gt $budget){throw "Guide length $total exceeds $budget characters"}
}
if((& $cli guide --help | Out-String) -notmatch 'guide \[edit\|build\|resolve\|finish\]'){throw 'Missing help'}
& $cli guide unknown 2>$null | Out-Null
if($LASTEXITCODE -ne 1){throw 'Invalid topic accepted'}
if(Test-Path -LiteralPath $missing){throw 'Guide wrote to the project'}
'PASS guide'
