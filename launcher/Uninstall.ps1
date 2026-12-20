$ErrorActionPreference = 'Stop'
$modDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$stateDir = Join-Path $modDir 'state'
$manifestPath = Join-Path $stateDir 'manifest.json'
$backupDir = Join-Path $stateDir 'backup'

function Fail([string]$message) {
    Write-Host ''
    Write-Host ('[错误] ' + $message)
    Write-Host ''
    exit 1
}

if (-not (Test-Path -LiteralPath $manifestPath)) {
    Fail '没有找到安装记录（可能已经卸载过，或者安装没有完成）。'
}

try {
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json
} catch {
    Fail '安装记录损坏，无法安全卸载。'
}

$gameDir = [string]$manifest.GamePath
if ([string]::IsNullOrWhiteSpace($gameDir)) {
    Fail '安装记录里没有游戏目录。'
}

if (Get-Process -Name 'Overcooked' -ErrorAction SilentlyContinue) {
    Fail 'Overcooked 正在运行。请先完全关闭游戏，再运行卸载。'
}

# 关闭从本文件夹启动的联机桥接（如果它还在后台）。
$helper = Join-Path $modDir 'hklan-input-bridge.exe'
Get-Process -ErrorAction SilentlyContinue | Where-Object {
    try { $_.Path -eq $helper } catch { $false }
} | ForEach-Object {
    try { Stop-Process -Id $_.Id -Force } catch {}
}

$errors = New-Object System.Collections.Generic.List[string]
$rootFiles = @('winhttp.dll', 'doorstop_config.ini', '.doorstop_version', 'steam_appid.txt')
$rootBackedUp = @($manifest.RootFilesBackedUp)

if (Test-Path -LiteralPath $gameDir) {
    $bep = Join-Path $gameDir 'BepInEx'
    $bepBackup = Join-Path $backupDir 'BepInEx'
    if ($manifest.BepInExBackedUp) {
        if (Test-Path -LiteralPath $bepBackup) {
            if (Test-Path -LiteralPath $bep) {
                try {
                    Remove-Item -LiteralPath $bep -Recurse -Force
                } catch {
                    $errors.Add('无法移除 BepInEx 目录: ' + $_.Exception.Message)
                }
            }
            if (-not (Test-Path -LiteralPath $bep)) {
                try {
                    Copy-Item -LiteralPath $bepBackup -Destination $gameDir -Recurse -Force
                    Write-Host '已恢复原来的 BepInEx 目录。'
                } catch {
                    $errors.Add('无法恢复 BepInEx 备份: ' + $_.Exception.Message)
                }
            }
        } else {
            $errors.Add('安装时备份了 BepInEx，但备份文件不存在；为避免误删，未清除当前 BepInEx。')
        }
    } else {
        if (Test-Path -LiteralPath $bep) {
            try {
                Remove-Item -LiteralPath $bep -Recurse -Force
                Write-Host '已移除 BepInEx 目录。'
            } catch {
                $errors.Add('无法移除 BepInEx 目录: ' + $_.Exception.Message)
            }
        }
    }

    foreach ($file in $rootFiles) {
        $dst = Join-Path $gameDir $file
        $bak = Join-Path $backupDir $file
        $wasBackedUp = $rootBackedUp -contains $file
        if ($wasBackedUp) {
            if (Test-Path -LiteralPath $bak) {
                if (Test-Path -LiteralPath $dst) {
                    try { Remove-Item -LiteralPath $dst -Force } catch { $errors.Add(('无法移除 ' + $file + ': ' + $_.Exception.Message)) }
                }
                if (-not (Test-Path -LiteralPath $dst)) {
                    try {
                        Copy-Item -LiteralPath $bak -Destination $dst -Force
                        Write-Host ('已恢复原文件: ' + $file)
                    } catch {
                        $errors.Add(('无法恢复 ' + $file + ': ' + $_.Exception.Message))
                    }
                }
            } else {
                $errors.Add(('安装时备份了 ' + $file + '，但备份文件不存在；为避免误删，未清除当前文件。'))
            }
        } else {
            if (Test-Path -LiteralPath $dst) {
                try {
                    Remove-Item -LiteralPath $dst -Force
                    Write-Host ('已移除: ' + $file)
                } catch {
                    $errors.Add(('无法移除 ' + $file + ': ' + $_.Exception.Message))
                }
            }
        }
    }
} else {
    $errors.Add(('游戏目录不存在，未恢复/移除游戏文件: ' + $gameDir))
}

# 桌面快捷方式。
$shortcutPath = [string]$manifest.ShortcutPath
if (-not [string]::IsNullOrWhiteSpace($shortcutPath)) {
    $shortcutBackup = Join-Path $backupDir ('shortcut-' + [IO.Path]::GetFileName($shortcutPath))
    if (Test-Path -LiteralPath $shortcutPath) {
        try { Remove-Item -LiteralPath $shortcutPath -Force } catch { $errors.Add('无法移除桌面快捷方式: ' + $_.Exception.Message) }
    }
    if (Test-Path -LiteralPath $shortcutBackup) {
        try {
            Copy-Item -LiteralPath $shortcutBackup -Destination $shortcutPath -Force
            Write-Host '已恢复原有桌面快捷方式。'
        } catch {
            $errors.Add('无法恢复桌面快捷方式: ' + $_.Exception.Message)
        }
    }
}

if ($errors.Count -gt 0) {
    Write-Host ''
    Write-Host '卸载没有完全成功：'
    foreach ($e in $errors) { Write-Host ('  - ' + $e) }
    Write-Host ''
    Write-Host ('安装记录和备份仍保留在: ' + $stateDir)
    Write-Host '请先处理上面的问题，然后再运行一次 卸载.bat。'
    exit 1
}

try {
    Remove-Item -LiteralPath $stateDir -Recurse -Force
} catch {
    Write-Host ('[警告] 无法清理安装记录目录: ' + $_.Exception.Message)
}

Write-Host ''
Write-Host '卸载完成。'
Write-Host ('游戏目录: ' + $gameDir)
Write-Host '联机文件已从游戏目录移除；原有的 BepInEx/加载文件（如果有）已恢复。'
Write-Host '联机文件夹本身还在；确认不需要后，可以手动删除整个 OvercookedHKLAN 文件夹。'
