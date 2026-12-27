#requires -Version 7.0
param([switch]$Portable)
$ErrorActionPreference = 'Stop'
$app = Join-Path $PSScriptRoot 'app'
$exe = Join-Path $app 'Slate.exe'
if (!$Portable -and (Get-Process -Name Slate -ErrorAction SilentlyContinue | Where-Object Path -EQ $exe)) {
    throw 'Close AgentSlate before rebuilding the active client.'
}
Push-Location (Join-Path $PSScriptRoot 'src')
try {
    # Build separately so a failed compilation cannot partially update the live client.
    $stage = Join-Path $PWD ('bin/stage-' + [guid]::NewGuid().ToString('N'))
    dotnet build Slate.csproj -c Release --output $stage
    if ($LASTEXITCODE) { throw 'AgentSlate build failed.' }
    $required = @(
        'Slate.exe','Slate.dll','Slate.runtimeconfig.json','Slate.deps.json'
        'WebView2Loader.dll','Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll'
        'LICENSE','THIRD_PARTY_NOTICES.md','www/index.html','www/slate.ico','www/app.css','www/desktop.css'
        'www/language.js','www/app.js','www/board.js'
    )
    foreach ($file in $required) {
        if (-not (Test-Path -LiteralPath (Join-Path $stage $file) -PathType Leaf)) { throw "Missing build output: $file" }
    }
    if ($Portable) {
        # Only export verified build files. Never copy the working installation.
        $package = New-Item -ItemType Directory -Path (Join-Path $PWD ('bin/portable-' + [guid]::NewGuid().ToString('N')))
        New-Item -ItemType Directory -Path "$package/app/www" | Out-Null
        foreach ($file in $required) {
            Copy-Item -LiteralPath (Join-Path $stage $file) -Destination "$package/app/$file"
        }
        Copy-Item -LiteralPath "$PSScriptRoot/slate.ps1","$PSScriptRoot/LICENSE","$PSScriptRoot/THIRD_PARTY_NOTICES.md","$PSScriptRoot/PORTABLE.md" -Destination $package.FullName
        Write-Output $package.FullName
        return
    }
    $previous = Join-Path $PWD ('bin/previous-' + [guid]::NewGuid().ToString('N'))
    if ([IO.Directory]::Exists($app)) {
        if ((Get-Item -LiteralPath $app).Attributes.HasFlag([IO.FileAttributes]::ReparsePoint) -or
            -not (Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Unexpected app directory.' }
        [IO.Directory]::Move($app, $previous)
    }
    try {
        [IO.Directory]::Move($stage, $app)
    } catch {
        if ([IO.Directory]::Exists($previous) -and -not [IO.Directory]::Exists($app)) {
            [IO.Directory]::Move($previous, $app)
        }
        throw
    }
    Write-Output $exe
} finally { Pop-Location }

