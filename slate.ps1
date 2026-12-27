#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$parameters = @($args)
$language = $env:SLATE_LANG
if ($parameters[0] -ceq '--lang') {
    if ($parameters.Count -lt 3 -or $parameters[1] -notin 'ko','en') { throw 'Usage: slate.ps1 --lang ko|en COMMAND' }
    $language = $parameters[1]
    $parameters = $parameters[2..($parameters.Count-1)]
}
$client = Join-Path $PSScriptRoot 'app/Slate.dll'
if (!$parameters.Count) { $parameters = @('help') }
if (!(Test-Path -LiteralPath $client -PathType Leaf)) {
    if ($language -eq 'en') { throw 'Run build.ps1 first.' }
    throw '먼저 build.ps1을 실행하세요.'
}
if ($parameters[0] -eq 'open' -and $parameters[1] -in @('--help','-h')) { Write-Output 'slate.ps1 open [SOURCE]'; exit 0 }
$launch = $null
if ($parameters[0] -eq 'open') {
    if ($parameters.Count -gt 2) { throw 'Usage: slate.ps1 open [SOURCE]' }
    $launch = @{FilePath = (Join-Path $PSScriptRoot 'app/Slate.exe'); WorkingDirectory = (Split-Path -Parent $client)}
    if ($parameters.Count -eq 2) {
        $source = Get-Item -LiteralPath $parameters[1]
        if (!$source.PSIsContainer) {
            if ($language -eq 'en') { throw 'Select a source folder.' }
            throw '원본 폴더를 선택하세요.'
        }
        $launch.ArgumentList = @('--project', ('"' + $source.FullName + '"'))
    }
}
if ($parameters[0] -in @('--directory','--workspace')) { $parameters[0] = '--project' }
if ($parameters[0] -eq '--project' -and $parameters.Count -lt 3) { throw 'Usage: slate.ps1 --project SOURCE COMMAND' }
for ($i=1; $i -lt $parameters.Count; $i++) {
    if ($parameters[$i-1] -in @('--ext','--fields') -and $parameters[$i] -is [array]) {
        $parameters[$i]=$parameters[$i] -join ','
    }
}
$previousLanguage = $env:SLATE_LANG
try {
    $env:SLATE_LANG = $language
    if ($launch) {
        Start-Process @launch
        exit 0
    }
    if ($parameters[-1] -ceq '--key-stdin') {
        $input | & dotnet $client --cli @parameters
    } else {
        & dotnet $client --cli @parameters
    }
    exit $LASTEXITCODE
} finally {
    $env:SLATE_LANG = $previousLanguage
}

