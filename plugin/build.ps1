param(
    [Parameter(Mandatory = $true)][string]$GameDir,
    [Parameter(Mandatory = $true)][string]$BepInExCoreDir,
    [string]$OutFile = (Join-Path $PSScriptRoot 'HklanVirtualPads.dll')
)

$ErrorActionPreference = 'Stop'
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path -LiteralPath $csc)) {
    throw 'csc.exe not found. Install .NET Framework 4.x or edit $csc in plugin/build.ps1.'
}

$managed = Join-Path $GameDir 'Overcooked_Data\Managed'
$gameRefs = @(
    'mscorlib.dll',
    'System.dll',
    'System.Core.dll',
    'UnityEngine.dll',
    'Assembly-CSharp.dll',
    'Assembly-CSharp-firstpass.dll'
)
$bepRefs = @('BepInEx.dll', '0Harmony.dll')

$argsList = @(
    '/nologo',
    '/target:library',
    '/platform:anycpu',
    '/nostdlib+',
    '/noconfig',
    ('/out:' + $OutFile)
)
foreach ($name in $gameRefs) {
    $path = Join-Path $managed $name
    if (-not (Test-Path -LiteralPath $path)) { throw ('Missing game reference: ' + $path) }
    $argsList += ('/r:' + $path)
}
foreach ($name in $bepRefs) {
    $path = Join-Path $BepInExCoreDir $name
    if (-not (Test-Path -LiteralPath $path)) { throw ('Missing BepInEx reference: ' + $path) }
    $argsList += ('/r:' + $path)
}
$argsList += (Join-Path $PSScriptRoot 'HklanVirtualPads.cs')

& $csc @argsList
if ($LASTEXITCODE -ne 0) { throw 'Plugin compilation failed.' }
Write-Host ('Built plugin: ' + $OutFile)
