param(
    [int]$Role = 0,
    [string]$Room = '',
    [string]$WsUrl = 'ws://127.0.0.1:39878/ws/input',
    [switch]$NoPause
)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$manifestPath = Join-Path $here 'state\manifest.json'
$bridge = Join-Path $here 'hklan-input-bridge.exe'

function Fail([string]$message) {
    Write-Host ''
    Write-Host ('[错误] ' + $message)
    Write-Host ''
    exit 1
}

if (-not (Test-Path -LiteralPath $manifestPath)) {
    Fail '还没有安装。请先运行联机文件夹里的 安装.bat，再运行启动器。'
}
try {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
} catch {
    Fail '安装记录损坏，请重新运行 安装.bat。'
}
$gameDir = [string]$manifest.GamePath
$exe = Join-Path $gameDir 'Overcooked.exe'
if (-not (Test-Path -LiteralPath $exe)) {
    Fail ('找不到游戏: ' + $exe + '。请确认游戏目录，或重新运行 安装.bat。')
}
if (-not (Test-Path -LiteralPath $bridge)) {
    Fail '找不到 hklan-input-bridge.exe，请重新解压联机文件夹。'
}
if (-not (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\HklanVirtualPads.dll'))) {
    Fail '游戏目录里没有联机插件，安装可能不完整。请运行 卸载.bat 后再运行 安装.bat。'
}

while ($Role -ne 1 -and $Role -ne 2) {
    $choice = Read-Host '选择角色：1=房主(1P)，2=朋友(2P)'
    if ($choice -eq '2') { $Role = 2 }
    elseif ($choice -eq '1') { $Role = 1 }
    else { Write-Host '请输入 1 或 2。' }
}

Write-Host '=============================================='
Write-Host '  HKLAN Overcooked 联机启动器'
if ($Role -eq 1) {
    Write-Host '  你的角色: 房主 / 1P'
} else {
    Write-Host '  你的角色: 朋友 / 2P'
}
Write-Host '=============================================='
Write-Host ''

if (-not (Get-Process -Name 'steam' -ErrorAction SilentlyContinue)) {
    Fail '没有检测到 Steam。请先打开 Steam 并登录，再运行本启动器。'
}
if (Get-Process -Name 'Overcooked' -ErrorAction SilentlyContinue) {
    Fail 'Overcooked 已经在运行，请先关闭它再启动联机。'
}

if ([string]::IsNullOrWhiteSpace($Room)) {
    Write-Host '房间号用于让两台电脑配对。'
    Write-Host '双方输入相同的房间号即可；直接回车使用默认 HKLAN1。'
    $Room = Read-Host '请输入房间号'
}
if ([string]::IsNullOrWhiteSpace($Room)) { $Room = 'HKLAN1' }
$Room = $Room.Trim().ToUpperInvariant()
if ($Room.Length -gt 32) { $Room = $Room.Substring(0, 32) }

Get-Process -ErrorAction SilentlyContinue | Where-Object {
    try { $_.Path -eq $bridge } catch { $false }
} | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force } catch {}
}

$env:HKLAN_ROOM = $Room
$env:HKLAN_PLAYER = [string]$Role
$env:HKLAN_WS_URL = $WsUrl
$env:HKLAN_BRIDGE_PORT = '39880'
$env:HKLAN_PLUGIN_PORT = '39881'
Remove-Item Env:HKLAN_INPUT_FILE -ErrorAction SilentlyContinue
Remove-Item Env:HKLAN_OVERLAY -ErrorAction SilentlyContinue
$env:HKLAN_BRIDGE_LOG = Join-Path $env:TEMP 'hklan-input-bridge.log'

$configDir = Join-Path $env:LOCALAPPDATA 'HKLAN'
New-Item -ItemType Directory -Force -Path $configDir | Out-Null
$configFile = Join-Path $configDir 'launch.ini'
$configLines = @(
    ('Room=' + $Room),
    ('Player=' + $Role),
    ('WsUrl=' + $WsUrl),
    'BridgePort=39880',
    'PluginPort=39881'
)
[IO.File]::WriteAllLines($configFile, $configLines, (New-Object System.Text.UTF8Encoding($false)))
$env:HKLAN_CONFIG = $configFile

Write-Host ''
Write-Host ('房间号: ' + $Room)
Write-Host ('游戏目录: ' + $gameDir)
Write-Host '正在启动联机桥接，并通过 Steam 启动游戏（Steam 云存档会正常同步）...'
Write-Host ''

$bridgeProc = $null
$gameProc = $null
try {
    $bridgeProc = Start-Process -FilePath $bridge -WorkingDirectory $here -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 900
    if ($bridgeProc.HasExited) {
        Fail ('联机桥接启动失败，请查看日志: ' + $env:HKLAN_BRIDGE_LOG)
    }

    $steamExe = ''
    try {
        $steamExe = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name SteamExe -ErrorAction SilentlyContinue).SteamExe
    } catch {
    }
    if ([string]::IsNullOrWhiteSpace($steamExe)) {
        $steamPath = ''
        try {
            $steamPath = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue).SteamPath
        } catch {
        }
        if (-not [string]::IsNullOrWhiteSpace($steamPath)) {
            $steamExe = Join-Path ($steamPath -replace '/', '\') 'steam.exe'
        }
    }
    if (-not [string]::IsNullOrWhiteSpace($steamExe) -and (Test-Path -LiteralPath $steamExe)) {
        Start-Process -FilePath $steamExe -ArgumentList '-applaunch', '448510' | Out-Null
    } else {
        Start-Process -FilePath 'steam://rungameid/448510' | Out-Null
    }

    $gameProc = $null
    $launchDeadline = (Get-Date).AddSeconds(90)
    while ((Get-Date) -lt $launchDeadline) {
        Start-Sleep -Milliseconds 700
        if ($bridgeProc.HasExited) {
            Fail ('联机桥接在游戏启动前退出了，请查看日志: ' + $env:HKLAN_BRIDGE_LOG)
        }
        $candidate = Get-Process -Name 'Overcooked' -ErrorAction SilentlyContinue | Where-Object {
            try { $_.Path -eq $exe } catch { $false }
        } | Select-Object -First 1
        if ($candidate) {
            $gameProc = $candidate
            break
        }
    }
    if (-not $gameProc) {
        Fail '通过 Steam 启动 Overcooked 超时。请确认 Steam 已登录，并且游戏能在 Steam 里正常启动。'
    }

    Add-Type @'
using System;
using System.Runtime.InteropServices;
public static class HklanLauncherWin {
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] public static extern bool MoveWindow(IntPtr hWnd, int X, int Y, int W, int H, bool repaint);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
}
'@
    $monitorUntil = (Get-Date).AddSeconds(35)
    $broughtFront = $false
    $sized = $false
    while ((Get-Date) -lt $monitorUntil) {
        Start-Sleep -Milliseconds 500
        if ($gameProc.HasExited) { break }
        $gameProc.Refresh()
        $hwnd = $gameProc.MainWindowHandle
        if ($hwnd -eq [IntPtr]::Zero) { continue }
        $iconic = [HklanLauncherWin]::IsIconic($hwnd)
        if ($iconic -or -not $sized) {
            [void][HklanLauncherWin]::ShowWindow($hwnd, 9)
            [void][HklanLauncherWin]::MoveWindow($hwnd, 0, 0, 960, 540, $true)
            $sized = $true
        }
        if (-not $broughtFront) {
            [void][HklanLauncherWin]::SetForegroundWindow($hwnd)
            $broughtFront = $true
        }
    }

    if ($gameProc.HasExited) {
        Fail '游戏进程已退出。请确认 Steam 正在运行且游戏能正常打开。'
    }

    Write-Host '----------------------------------------------'
    Write-Host '游戏已通过 Steam 启动，云存档会自动同步。'
    Write-Host '如果 Steam 弹出云存档冲突提示，请选“上传本地存档/本地文件较新”。'
    Write-Host '标题画面：朋友（2P）先按一次 空格 加入。'
    Write-Host '然后房主（1P）按一次 空格 加入并进入主菜单。'
    Write-Host '菜单由房主操作；进入关卡后两人各控各的厨师。'
    Write-Host '游戏中：WASD/方向键移动，空格=A，Ctrl=X，Alt/Esc=B，T=Y。'
    Write-Host '游戏画面左上角会显示联机状态（BRIDGE / PEER）。'
    Write-Host '关闭游戏后，这个窗口会自动结束。'
    Write-Host '----------------------------------------------'

    while (-not $gameProc.HasExited) {
        Start-Sleep -Milliseconds 700
        $gameProc.Refresh()
    }
} finally {
    if ($bridgeProc -and -not $bridgeProc.HasExited) {
        try { Stop-Process -Id $bridgeProc.Id -Force } catch {}
    }
    Write-Host ''
    Write-Host '游戏已退出，联机桥接已关闭。'
}
