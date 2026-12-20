param(
    [string]$GamePath = '',
    [switch]$DetectOnly
)

$ErrorActionPreference = 'Stop'
$modDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$payload = Join-Path $modDir 'payload'
$stateDir = Join-Path $modDir 'state'
$manifestPath = Join-Path $stateDir 'manifest.json'
$backupDir = Join-Path $stateDir 'backup'

function Fail([string]$message) {
    Write-Host ''
    Write-Host ('[错误] ' + $message)
    Write-Host ''
    exit 1
}

function Find-OvercookedDirs {
    $found = New-Object System.Collections.Generic.List[string]

    # 如果联机文件夹本身放在游戏目录里，优先使用它的上一级。
    $parent = Split-Path -Parent $modDir
    if ($parent -and (Test-Path -LiteralPath (Join-Path $parent 'Overcooked.exe'))) {
        $found.Add($parent)
    }

    $steam = ''
    try {
        $steam = (Get-ItemProperty -Path 'HKCU:\Software\Valve\Steam' -Name SteamPath -ErrorAction SilentlyContinue).SteamPath
    } catch {
    }

    $libs = New-Object System.Collections.Generic.List[string]
    if (-not [string]::IsNullOrWhiteSpace($steam)) {
        $steam = $steam -replace '/', '\'
        $libs.Add($steam)
        $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
        if (Test-Path -LiteralPath $vdf) {
            try {
                $text = Get-Content -LiteralPath $vdf -Raw
                $vdfMatches = [regex]::Matches($text, '"path"\s+"([^"]+)"')
                foreach ($m in $vdfMatches) {
                    $libPath = $m.Groups[1].Value -replace '\\\\', '\'
                    if (-not [string]::IsNullOrWhiteSpace($libPath)) { $libs.Add($libPath) }
                }
                $vdfMatches2 = [regex]::Matches($text, '(?m)^\s*"\d+"\s+"([^"]+)"')
                foreach ($m in $vdfMatches2) {
                    $libPath = $m.Groups[1].Value -replace '\\\\', '\'
                    if (-not [string]::IsNullOrWhiteSpace($libPath)) { $libs.Add($libPath) }
                }
            } catch {
            }
        }
    }

    foreach ($common in @(
        'C:\Program Files (x86)\Steam',
        'C:\Program Files\Steam',
        'D:\Steam',
        'D:\SteamLibrary',
        'E:\SteamLibrary'
    )) {
        if (Test-Path -LiteralPath $common) { $libs.Add($common) }
    }

    foreach ($lib in ($libs | Select-Object -Unique)) {
        $candidate = Join-Path $lib 'steamapps\common\Overcooked'
        if (Test-Path -LiteralPath (Join-Path $candidate 'Overcooked.exe')) {
            $found.Add($candidate)
        }
    }

    # 兜底：扫描各盘符的常见 Steam 库位置。
    try {
        $drives = Get-PSDrive -PSProvider FileSystem | Where-Object { $_.Root -match '^[A-Za-z]:\\$' }
        foreach ($drive in $drives) {
            foreach ($rel in @(
                'steamapps\common\Overcooked',
                'SteamLibrary\steamapps\common\Overcooked',
                'Steam\steamapps\common\Overcooked'
            )) {
                $candidate = Join-Path $drive.Root $rel
                if (Test-Path -LiteralPath (Join-Path $candidate 'Overcooked.exe')) {
                    $found.Add($candidate)
                }
            }
        }
    } catch {
    }

    $unique = New-Object 'System.Collections.Generic.HashSet[string]' ([System.StringComparer]::OrdinalIgnoreCase)
    $ordered = New-Object System.Collections.Generic.List[string]
    foreach ($item in $found) {
        $full = $item
        try { $full = [IO.Path]::GetFullPath($item) } catch { }
        if ($unique.Add($full)) { $ordered.Add($full) }
    }
    return @($ordered)
}

function Read-GameDirFromUser {
    Write-Host '请在 Steam 里右键 Overcooked -> 管理 -> 浏览本地文件，复制地址栏里的路径。'
    $value = Read-Host '粘贴 Overcooked 游戏目录路径'
    if ([string]::IsNullOrWhiteSpace($value)) { Fail '没有输入游戏目录。' }
    return $value.Trim().Trim('"')
}

# 解析游戏目录。
$gameDir = ''
$candidates = @(Find-OvercookedDirs)
if ($DetectOnly) {
    Write-Host '检测到的 Overcooked 目录:'
    if ($candidates.Count -eq 0) {
        Write-Host '  (none)'
    } else {
        foreach ($candidate in $candidates) { Write-Host ('  ' + $candidate) }
    }
    exit 0
}
if (-not [string]::IsNullOrWhiteSpace($GamePath)) {
    $gameDir = $GamePath.Trim().Trim('"')
} elseif ($candidates.Count -eq 1) {
    $gameDir = $candidates[0]
    Write-Host ('找到游戏目录: ' + $gameDir)
    $answer = Read-Host '使用这个目录安装？[Y/n]'
    if ($answer -match '^[Nn]') { $gameDir = Read-GameDirFromUser }
} elseif ($candidates.Count -gt 1) {
    Write-Host '找到多个 Overcooked 目录：'
    for ($i = 0; $i -lt $candidates.Count; $i++) {
        Write-Host ('  [{0}] {1}' -f ($i + 1), $candidates[$i])
    }
    $sel = Read-Host '输入序号（直接回车=1），或直接粘贴完整路径'
    if ([string]::IsNullOrWhiteSpace($sel)) { $sel = '1' }
    if ($sel -match '^\d+$' -and [int]$sel -ge 1 -and [int]$sel -le $candidates.Count) {
        $gameDir = $candidates[[int]$sel - 1]
    } else {
        $gameDir = $sel.Trim().Trim('"')
    }
} else {
    Write-Host '没有自动找到 Overcooked 游戏目录。'
    $gameDir = Read-GameDirFromUser
}

if ([string]::IsNullOrWhiteSpace($gameDir) -or -not (Test-Path -LiteralPath (Join-Path $gameDir 'Overcooked.exe'))) {
    Fail ('这个目录里没有 Overcooked.exe，可能不是游戏目录: ' + $gameDir)
}
$gameDir = (Resolve-Path -LiteralPath $gameDir).Path

if (Get-Process -Name 'Overcooked' -ErrorAction SilentlyContinue) {
    Fail 'Overcooked 正在运行。请先完全关闭游戏，再运行安装。'
}
if (Test-Path -LiteralPath $manifestPath) {
    Fail '这个联机文件夹已经安装过。如果要重新安装，请先运行 卸载.bat，再运行 安装.bat。'
}

$required = @(
    'BepInEx\core\BepInEx.Preloader.dll',
    'BepInEx\plugins\HklanVirtualPads.dll',
    'winhttp.dll',
    'doorstop_config.ini',
    '.doorstop_version',
    'steam_appid.txt'
)
foreach ($rel in $required) {
    if (-not (Test-Path -LiteralPath (Join-Path $payload $rel))) {
        Fail ('安装包不完整，缺少: ' + $rel)
    }
}

# 如果上次安装中断留下了 state 但没有 manifest，把它挪到一边，避免覆盖旧备份。
if (Test-Path -LiteralPath $stateDir) {
    $archive = Join-Path $modDir ('state-old-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
    try {
        Move-Item -LiteralPath $stateDir -Destination $archive -Force
    } catch {
        Fail '发现上次安装留下的 state 目录，且无法移动它。请先手动检查该目录。'
    }
}
New-Item -ItemType Directory -Force -Path $backupDir | Out-Null

Write-Host ''
Write-Host ('游戏目录: ' + $gameDir)
Write-Host '正在备份现有文件并安装...'

# 备份可能存在的 BepInEx 和根目录加载文件。
$existingBep = Join-Path $gameDir 'BepInEx'
$bepBackup = Join-Path $backupDir 'BepInEx'
$bepBackedUp = $false
if (Test-Path -LiteralPath $existingBep) {
    Copy-Item -LiteralPath $existingBep -Destination $bepBackup -Recurse -Force
    $bepBackedUp = $true
}

$rootFiles = @('winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'steam_appid.txt')
$rootBackedUp = @()
foreach ($file in $rootFiles) {
    $src = Join-Path $gameDir $file
    if (Test-Path -LiteralPath $src) {
        Copy-Item -LiteralPath $src -Destination (Join-Path $backupDir $file) -Force
        $rootBackedUp += $file
    }
}

# 桌面上如果已有同名快捷方式，也先备份。
$desktop = [Environment]::GetFolderPath('Desktop')
$shortcutPath = ''
if (-not [string]::IsNullOrWhiteSpace($desktop)) {
    $shortcutPath = Join-Path $desktop 'HKLAN Overcooked.lnk'
    if (Test-Path -LiteralPath $shortcutPath) {
        $shortcutBackup = Join-Path $backupDir ('shortcut-' + [IO.Path]::GetFileName($shortcutPath))
        Copy-Item -LiteralPath $shortcutPath -Destination $shortcutBackup -Force
    }
}

$manifest = [ordered]@{
    Installed = $true
    Version = '0.2.0'
    GamePath = $gameDir
    ModPath = $modDir
    InstalledAt = (Get-Date).ToString('o')
    BepInExBackedUp = $bepBackedUp
    RootFilesBackedUp = $rootBackedUp
    ShortcutPath = $shortcutPath
}
$json = $manifest | ConvertTo-Json -Depth 5
[IO.File]::WriteAllText($manifestPath, $json, (New-Object System.Text.UTF8Encoding($false)))

try {
    if (Test-Path -LiteralPath $existingBep) {
        Remove-Item -LiteralPath $existingBep -Recurse -Force
    }
    Copy-Item -LiteralPath (Join-Path $payload 'BepInEx') -Destination $gameDir -Recurse -Force
    foreach ($file in $rootFiles) {
        Copy-Item -LiteralPath (Join-Path $payload $file) -Destination $gameDir -Force
    }
    if (-not (Test-Path -LiteralPath (Join-Path $gameDir 'BepInEx\plugins\HklanVirtualPads.dll'))) {
        throw '插件文件没有复制成功'
    }
} catch {
    Fail ('复制文件失败: ' + $_.Exception.Message + '。请运行 卸载.bat 尝试恢复原状；如果提示没有权限，请右键 安装.bat 选择“以管理员身份运行”。')
}

if (-not [string]::IsNullOrWhiteSpace($shortcutPath)) {
    try {
        $wsh = New-Object -ComObject WScript.Shell
        $lnk = $wsh.CreateShortcut($shortcutPath)
        $lnk.TargetPath = Join-Path $modDir '启动联机.bat'
        $lnk.WorkingDirectory = $modDir
        $lnk.IconLocation = (Join-Path $gameDir 'Overcooked.exe') + ',0'
        $lnk.Description = 'HKLAN Overcooked 联机'
        $lnk.Save()
        Write-Host '已创建桌面快捷方式: HKLAN Overcooked'
    } catch {
        Write-Host ('[警告] 桌面快捷方式创建失败: ' + $_.Exception.Message)
    }
}

Write-Host ''
Write-Host '安装完成。'
Write-Host ('游戏目录: ' + $gameDir)
if ($bepBackedUp -or $rootBackedUp.Count -gt 0) {
    Write-Host '检测到原有 BepInEx 或加载文件，已备份；运行 卸载.bat 时会自动恢复。'
}
Write-Host '以后运行本文件夹里的 启动联机.bat（或桌面快捷方式）启动。'
Write-Host '卸载请运行本文件夹里的 卸载.bat；卸载后联机文件夹本身可以手动删除。'
