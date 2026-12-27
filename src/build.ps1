param([switch]$Check, [switch]$Preview)
$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (!(Test-Path -LiteralPath $compiler)) {
    $compiler = Join-Path $env:windir 'Microsoft.NET\Framework\v4.0.30319\csc.exe'
}
$project = Split-Path -Parent $PSScriptRoot
$sources = (Get-ChildItem -LiteralPath $PSScriptRoot -File -Filter '*.cs').FullName
if ($Check -or $Preview) {
    $build = [IO.Directory]::CreateDirectory((Join-Path $project '.build')).FullName
    $target = Join-Path $build ("ADM-Check-" + [guid]::NewGuid() + ".exe")
    try {
        & $compiler /nologo /codepage:65001 /r:System.Runtime.Serialization.dll /define:CHECK /main:AudioDeviceManager.Check "/out:$target" $sources "$PSScriptRoot\tests\Check.cs"
        if ($LASTEXITCODE) { throw 'Test build failed.' }
        if ($Preview) { & $target (Join-Path $build 'menu-preview.png') }
        else { & $target }
        if ($LASTEXITCODE) { throw 'Checks failed.' }
    } finally {
        if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target }
    }
} else {
    & $compiler /nologo /codepage:65001 /r:System.Runtime.Serialization.dll /optimize+ /target:winexe "/out:$project\AudioDeviceManager.exe" $sources
    if ($LASTEXITCODE) { throw 'Build failed. Close the menu and retry.' }
}
