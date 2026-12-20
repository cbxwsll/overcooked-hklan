# 构建与打包

本文假设你在 Windows 上，用自己合法的 Overcooked 1（Steam）副本来构建和测试。

## 需要准备

- Overcooked 1（Steam，当前版本），以及游戏目录中的 `Overcooked_Data\Managed\` DLL；
- BepInEx **5.4.23.6 x86**（32 位，Overcooked 是 32 位 Unity 5.5 游戏）；
- .NET Framework 4.x 的 `csc.exe`（通常位于 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`）；
- Node.js 18+（只用于 `relay/`）；
- Windows PowerShell 5.1。

本仓库不包含 BepInEx 二进制和游戏资源。BepInEx 可以从
<https://github.com/BepInEx/BepInEx/releases> 下载；请保留其许可证文件。

## 1. 构建插件

```powershell
.\plugin\build.ps1 `
  -GameDir "D:\Steam\steamapps\common\Overcooked" `
  -BepInExCoreDir "D:\path\to\payload\BepInEx\core" `
  -OutFile ".\build\HklanVirtualPads.dll"
```

`-BepInExCoreDir` 指向 BepInEx 的 `core` 目录（需要 `BepInEx.dll` 和 `0Harmony.dll`）。
插件的编译选项是 `/nostdlib+ /noconfig`，程序集引用来自游戏 `Managed` 目录和 BepInEx core。

## 2. 构建桥接程序

```powershell
.\bridge\build.ps1 -OutFile ".\build\hklan-input-bridge.exe"
```

它只依赖 .NET Framework 的 `System.dll` / `System.Core.dll`。输出是普通的 .NET Framework 4.x 可执行文件。

## 3. 启动输入转发服务

```powershell
cd relay
npm install
$env:PORT = "39878"   # 可选，默认 39878
npm start
```

默认监听 `0.0.0.0:39878`，WebSocket 路径 `/ws/input`。本机测试地址：

```
ws://127.0.0.1:39878/ws/input
```

公网使用时建议放在 TLS 反向代理后面，例如 Caddy 的 `/hk` 路径：

```
example.com {
    handle_path /hk/* {
        reverse_proxy 127.0.0.1:39878
    }
}
```

然后客户端地址是：

```
wss://example.com/hk/ws/input
```

输入转发服务没有账号认证，只靠房间号配对；不要直接暴露给不可信网络。

## 4. 组装 `OvercookedHKLAN` 文件夹

目标是得到下面这个可分发目录（注意 `payload` 之外的文件留在联机文件夹里，不安装进游戏目录）：

```
OvercookedHKLAN/
├─ Install.ps1
├─ Uninstall.ps1
├─ Start-OvercookedHKLAN.ps1
├─ 安装.bat
├─ 卸载.bat
├─ 启动联机.bat
├─ 我是房主.bat
├─ 我是朋友.bat
├─ hklan-input-bridge.exe
├─ payload/
│  ├─ BepInEx/
│  │  ├─ core/            ← BepInEx zip 解压内容
│  │  └─ plugins/
│  │     └─ HklanVirtualPads.dll
│  ├─ winhttp.dll
│  ├─ doorstop_config.ini
│  ├─ .doorstop_version
│  └─ steam_appid.txt
└─ 使用说明.txt（可选）
```

步骤：

1. 把 `launcher/` 下的脚本和 BAT 复制到 `OvercookedHKLAN/`；
2. 把 `bridge/build.ps1` 的输出 `hklan-input-bridge.exe` 复制到 `OvercookedHKLAN/`；
3. 解压 BepInEx 5.4.23.6 x86，把 `BepInEx/`、`winhttp.dll`、`doorstop_config.ini`、`.doorstop_version` 放进 `payload/`；
4. 把编译好的 `HklanVirtualPads.dll` 放进 `payload/BepInEx/plugins/`；
5. 在 `payload/` 写 `steam_appid.txt`，内容为 `448510`；
6. 设置默认转发地址：修改 `Start-OvercookedHKLAN.ps1` 的 `$WsUrl` 默认值，或者在单独调用脚本时传 `-WsUrl`。`.bat` 文件不带参数，默认值就是实际使用的地址。

> `payload` 里的东西会在运行 `安装.bat` 时复制进游戏目录；联机文件夹里的脚本和 `hklan-input-bridge.exe` 留在原处。  
> 安装前如果游戏目录已有 `BepInEx` 或根目录加载文件，脚本会先备份到 `state/backup`；运行 `卸载.bat` 时恢复。

## 5. 启动与测试

1. 两台电脑都保持 Steam 登录；
2. 各自运行 `安装.bat`（安装到 Steam 的 Overcooked 目录；游戏目录可在 Steam 里右键 Overcooked → 管理 → 浏览本地文件 找到）；
3. 各自运行 `启动联机.bat`，选择角色：房主选 1，朋友选 2，输入相同房间号；
4. 启动器会先起桥接，再通过 Steam 启动游戏；看到标题画面后按 `空格` 加入。朋友先按，房主后按；
5. 房主操作菜单进入战役模式。

### 本地自测（不联机）

不设置 `HKLAN_ROOM` / `HKLAN_PLAYER` 环境变量，也不使用启动器时，插件会进入“本地测试模式”：两个虚拟手柄都镜像本机键盘。这可以用来单独验证虚拟手柄、按键映射和菜单。

也可以用 `HKLAN_INPUT_FILE` 指定一个文本状态文件，让插件用文件输入代替键盘（用于自动化测试）。这是开发辅助功能，不开启时读键盘。

## 排查

- 插件是否加载：看游戏目录的 `Overcooked_Data\output_log.txt`，搜索 `HKLAN Virtual Pads` / `BepInEx`；
- BepInEx 的磁盘日志通常在 `BepInEx\LogOutput.log`，某些启动方式下插件日志只出现在 `output_log.txt`；
- 桥接：`%TEMP%\hklan-input-bridge.log`；
- 插件状态：`%TEMP%\hklan-state-<游戏进程号>.log`；
- 启动器会写 `%LOCALAPPDATA%\HKLAN\launch.ini`；确认 `Room`、`Player`、`WsUrl` 与实际一致；
- 如果 Steam 弹出云存档冲突，选“上传本地存档 / 本地文件较新”。
