param(
    [string]$OutFile = (Join-Path $PSScriptRoot 'hklan-input-bridge.exe')
)

$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw 'csc.exe not found. Install .NET Framework 4.x or edit $csc in bridge/build.ps1.'
}

& $csc /nologo /target:exe /platform:anycpu /optimize+ ('/out:' + $OutFile) /r:System.dll /r:System.Core.dll (Join-Path $PSScriptRoot 'InputBridge.cs')
if ($LASTEXITCODE -ne 0) { throw 'Bridge compilation failed.' }
Write-Host ('Built bridge: ' + $OutFile)
