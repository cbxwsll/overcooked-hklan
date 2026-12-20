# 架构与实现

## 总览

```
┌────────────── PC A ──────────────┐        ┌────────────── PC B ──────────────┐
│ Overcooked + BepInEx             │        │ Overcooked + BepInEx             │
│  ├─ HklanVirtualPads (plugin)    │        │  ├─ HklanVirtualPads (plugin)    │
│  │   ├─ 虚拟手柄 1 / 2            │        │  │   ├─ 虚拟手柄 1 / 2            │
│  │   └─ 本地 UDP ↔ plugin         │        │  │   └─ 本地 UDP ↔ plugin         │
│  └─ hklan-input-bridge (helper)  │        │  └─ hklan-input-bridge (helper)  │
└───────────────┬──────────────────┘        └───────────────┬──────────────────┘
                │ WebSocket: ws://.../ws/input?room=&player=  │
                └──────────────────► relay ◄──────────────────┘
```

每台电脑只有一份游戏。插件只负责两件事：

1. 让游戏看到两个虚拟控制器（而不是真实键盘/手柄）；
2. 把本地玩家和远端玩家的按键状态分别喂给这两个控制器。

游戏世界仍然是两份独立的 Overcooked 进程。这个项目**不做视频/音频串流**，也不做 Steam Remote Play。

## 插件 `HklanVirtualPads`

- BepInEx 5 插件（`com.hklan.overcooked.virtualpads`）。
- 通过 Harmony 在 `InControl.InputManager.SetupInternal` 之后挂载两个 `VirtualPad`（`InputDevice` 子类）。
- 通过反射读取 `PCPadInputProvider.m_allDevices`，移除真实键盘对应的 `StandardActionSet`；每帧把非虚拟 `InputDevice` 摘掉，保证游戏里只有两个虚拟手柄。
- 每帧 `VirtualPad.Update` 从 `PadHost.GetPadMask(padIndex)` 取一个位图并设置 InControl 控件：
  - 网络模式：本地玩家编号的虚拟手柄取本机键盘/输入，另一个取网络收到的远端位图；
  - 未配置网络时：两个手柄都镜像本机键盘（本地测试模式）。
- 通过 `OnGUI` 在屏幕左上角显示 `P1 HOST / P2 GUEST`、桥接与对端状态。
- 通过 Harmony 修改 `DLCListEntryBehaviour.IsVisible`：仅在网络模式下隐藏两个 DLC 菜单项，让有 DLC 和无 DLC 的双方主菜单一致。
- 不包含游戏状态同步；不写游戏内存；不修改存档格式。

### 输入位图

网络帧里的 `mask` 是 16 位按键状态：

| 位 | 含义 | 值 |
| --- | --- | --- |
| 0 | 上 | 1 |
| 1 | 下 | 2 |
| 2 | 左 | 4 |
| 3 | 右 | 8 |
| 4 | A | 16 |
| 5 | B | 32 |
| 6 | X | 64 |
| 7 | Y | 128 |
| 8 | LB | 256 |
| 9 | RB | 512 |
| 10 | Start | 1024 |
| 11 | Back | 2048 |
| 12 | L3 | 4096 |
| 13 | R3 | 8192 |
| 14 | LT | 16384 |
| 15 | RT | 32768 |

键盘默认映射见 README；方向键同时喂给左摇杆和 D-Pad，菜单和移动都能用。

### 配置

启动器写 `%LOCALAPPDATA%\HKLAN\launch.ini`：

```
Room=HKLAN1
Player=1
WsUrl=ws://127.0.0.1:39878/ws/input
BridgePort=39880
PluginPort=39881
```

- 插件通过 `Room` / `Player` / `BridgePort` / `PluginPort` 判断网络模式和端口；环境变量 `HKLAN_ROOM` / `HKLAN_PLAYER` 等优先级更高。
- 桥接程序通过 `WsUrl` / `Room` / `Player` / 端口读取相同文件；环境变量同样优先。
- 启动器会自己写这个文件，并把环境变量传给桥接进程；游戏由 Steam 启动，因此游戏内的插件只读文件。

### 测试辅助

- `HKLAN_INPUT_FILE` 环境变量可指向一个 `key=value` 文本状态文件（如 `a=1`、`up=1`），让本地输入来自文件而不是键盘。用于自动化测试。
- 本地无网络模式（不设置 `HKLAN_ROOM`/`HKLAN_PLAYER`）时，两个虚拟手柄都会镜像本机键盘。

## 桥接程序 `hklan-input-bridge`

- .NET Framework 4.x 控制台程序，使用 `ClientWebSocket`（`System.dll`）。
- 在一个本地 UDP 端口（默认 39880）接收插件发来的 `I <seq> <mask>`，通过 WebSocket 发送；
- 把 WebSocket 收到的远端 `I ...`、`PEER ...` 和控制状态转发给插件的 UDP 端口（默认 39881）；
- 周期性发送 `S 1/0`（WebSocket 连接状态）和 `PEER 1/0`（对端在线状态）给插件；
- 断线后自动重连（1.5 秒左右）。

注意：桥接程序不解析游戏状态；它只是把帧原样转发。

## 转发服务 `relay/relay.js`

- Node.js + `ws`，默认监听 `0.0.0.0:39878`，路径 `/ws/input`。
- 客户端连接：`/ws/input?room=<房间号>&player=<1|2>`。
- 同一房间最多两个客户端；同一玩家重复连接会替换旧连接。
- 双方都连接后互发 `PEER 1`；一方断开时给另一方发 `PEER 0`。
- 收到的消息原样转发给对端；服务不解析 `I` 帧，不保存历史输入。
- 健康检查：`GET /health`。

没有账号认证；请使用不可猜测的房间号，并在公网上放在 TLS 反向代理后。

## 安装/卸载

`Install.ps1`：

- 自动寻找 Steam 库里的 Overcooked 目录（注册表 + `libraryfolders.vdf` + 常见路径/盘符兜底）；
- 把已有 `BepInEx` 和根目录加载文件复制到联机文件夹的 `state/backup`；
- 写 `state/manifest.json`；
- 删除旧的 `BepInEx`，把 `payload` 复制进游戏目录；
- 在桌面创建 `HKLAN Overcooked` 快捷方式。

`Uninstall.ps1`：

- 根据 manifest 删除安装的 `BepInEx` 和根目录加载文件；
- 如果有备份则恢复原文件；如果原来没有 BepInEx，则直接移除；
- 清理桌面快捷方式；
- 删除 `state/`；联机文件夹本身保留。

**安装到游戏目录的东西只有**：`BepInEx/`、`winhttp.dll`、`doorstop_config.ini`、`.doorstop_version`、`steam_appid.txt`。启动器、桥接程序和脚本留在 `OvercookedHKLAN/` 里。

## Steam 启动与云存档

启动器不直接运行 `Overcooked.exe`，而是通过以下方式让 Steam 启动 448510：

- 优先使用注册表里的 `SteamExe`，执行 `steam.exe -applaunch 448510`；
- 否则通过 `steam://rungameid/448510` 协议。

这样 Steam 客户端会正常执行云存档的下载/上传流程。插件本身不再绕过 Steam 启动检查；仓库版本只支持从 Steam 启动。

> Steam 云存档按账号独立保存；它不会自动让两个不同 Steam 账号共享同一份进度。当前版本只保证两边各自的云存档正常；两人之间共享进度是后续工作。

## 已知限制

- **没有状态同步**：两边只同步输入。网络延迟、帧率、物理/随机数差异可能让两个世界逐渐偏离；需要实测。若无法保持同步，下一步只能做帧锁输入或主机状态同步。
- **没有帧锁**：本地输入立即生效，远端输入到达即生效；没有输入缓冲/回滚。
- **没有存档进度同步**：两边的 Steam 云各自同步自己的；跨账号共享进度未实现。
- **游戏版本绑定**：Harmony 钩子和反射依赖当前 Overcooked 1 / InControl 版本；更新后可能失效。
- **仅键盘**：物理手柄会被摘掉；两个玩家各自使用自己的键盘。
- **DLC 隐藏**：联机模式隐藏两个 DLC 菜单项，方便 DLC 拥有情况不同的双方对齐菜单；要玩 DLC 需要双方都有 DLC 或另行适配。
- **无认证的转发服务**：输入转发只靠房间号；请自行使用 TLS 和不可猜的房间号。
- **Windows / .NET Framework**：插件是 32 位 Unity Mono，桥接程序是 .NET Framework 4.x；不支持 Linux/macOS。
