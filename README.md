# Overcooked HKLAN

> 让两个人在两台电脑上各开一份《胡闹厨房1》（Overcooked, Steam），像本地双人一样共享菜单、各控一名厨师。
> 不是 Steam Remote Play，也不是串流：每台电脑本地渲染自己的游戏，只通过一个轻量 WebSocket 服务同步输入。

这是一个实验性的非官方 Mod，需要双方各自拥有 Steam 正版 Overcooked 1。仓库只包含我们自己的源代码、脚本和文档，**不包含游戏文件、游戏存档或 BepInEx 二进制**。

## 当前状态

已验证：

- 每台电脑注入两个虚拟 InControl 手柄，屏蔽真实键盘和物理手柄；
- 本地键盘控制自己的虚拟手柄，远端输入通过 WebSocket 转发到另一台电脑；
- 两个虚拟手柄都能加入游戏、进入主菜单；
- 联机模式下隐藏两个 DLC 菜单项，让有 DLC 和无 DLC 的双方主菜单一致；
- 安装/卸载脚本可以备份和恢复已有的 BepInEx 及加载文件；
- 启动器通过 Steam 启动游戏，Steam 云存档流程可以正常走 Steam。

**仍在验证：**

- 两台真实电脑完整进入关卡后，游戏世界是否始终一致（输入同步不等于确定性的状态同步）；
- 两台电脑之间的存档/进度同步。目前两边各自通过 Steam 云存档；跨账号共享进度还没有内置；
- 不同分辨率、帧率、输入延迟下的稳定性；以及其他 Overcooked 1 版本。

如果游戏本身在不同机器上不保持同步，下一步需要考虑状态同步而不是纯输入同步。欢迎测试后反馈。

## 组成部分

| 目录 | 内容 |
| --- | --- |
| `plugin/` | BepInEx 插件（C# / InControl / Harmony） |
| `bridge/` | Windows .NET Framework 小工具：本地 UDP ↔ WebSocket |
| `launcher/` | 安装、卸载、启动脚本（PowerShell + BAT） |
| `relay/` | 独立 Node.js 输入转发服务（`ws`） |
| `docs/` | 架构和构建说明 |
| `config/` | `launch.ini` 示例 |

## 工作方式

```
PC A (房主/P1)                           PC B (朋友/P2)
┌─────────────────────────┐             ┌─────────────────────────┐
│ Overcooked + BepInEx    │             │ Overcooked + BepInEx    │
│  ├─ 虚拟手柄 1 ← 本机键盘 │             │  ├─ 虚拟手柄 1 ← 远端输入 │
│  └─ 虚拟手柄 2 ← 远端输入 │             │  └─ 虚拟手柄 2 ← 本机键盘 │
│          ↕ 本地 UDP       │             │          ↕ 本地 UDP       │
│   hklan-input-bridge    │             │   hklan-input-bridge    │
└───────────┬─────────────┘             └───────────┬─────────────┘
            │  WebSocket (I seq mask)               │
            └──────────────► relay ◄─────────────────┘
```

- 每台电脑只运行一份游戏。
- 两台电脑都看到两个虚拟手柄：Pad 1 = 房主，Pad 2 = 朋友。
- 房主（P1）的菜单输入会同步到两边；朋友在菜单里先不要操作。
- 输入帧是极小的文本消息：`I <seq> <mask>`；`mask` 是方向、A/B/X/Y、LB/RB、Start/Back 等按键位图。
- 详细协议、Harmony 钩子、配置文件位置见 [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)。

## 快速开始

本仓库是**源码仓库**，需要自己构建。完整步骤见 [docs/BUILDING.md](docs/BUILDING.md)。大致流程：

1. 准备 Steam 正版 Overcooked 1、BepInEx **5.4.23.6 x86**、.NET Framework 4.x。
2. 用 `plugin/build.ps1` 编译插件，用 `bridge/build.ps1` 编译桥接程序。
3. 启动 `relay/`（`npm install && npm start`，或通过反向代理暴露）。
4. 按 [docs/BUILDING.md](docs/BUILDING.md) 组装 `OvercookedHKLAN` 文件夹（含 BepInEx payload）。
5. 两边各运行 `安装.bat`，再运行 `启动联机.bat`，选择角色和房间号。

### 使用方式（打包完成后）

1. 关闭游戏，保持 Steam 登录；运行 `安装.bat`，脚本会自动寻找 Overcooked 目录；如果原来已有 BepInEx，会先备份。
2. 启动 `启动联机.bat` 或桌面快捷方式，选择 `1=房主` 或 `2=朋友`，输入相同房间号。
3. 启动器会先启动联机桥接，再**通过 Steam 启动游戏**；这样云存档正常。
   - 必须用启动器启动，不要直接从 Steam 点开始，否则桥接没有起来。
4. 两边都到标题画面并显示 `PEER ONLINE` 后：
   - 朋友（P2）先按一次 `空格`；
   - 房主（P1）再按一次 `空格`。
5. 菜单由房主操作。联机模式会隐藏 `THE LOST MORSEL` 和 `FESTIVE SEASONING` 两个 DLC 菜单项，两边都只剩基础菜单；选择战役模式进入第一关。
6. 进入关卡后，各自用键盘控制自己的厨师。
7. 卸载：运行 `卸载.bat`；它会移除安装的 BepInEx 和加载文件，并恢复安装前的备份。

### 键位

| 动作 | 键盘 |
| --- | --- |
| 移动 | `WASD` / 方向键 |
| A（确认/互动） | `空格` |
| B（取消） | `Alt` / `Esc` |
| X | `Ctrl` |
| Y | `T` |
| LB / RB | 左/右 `Shift` |
| Start | `回车` |
| Back | `Tab` / `Backspace` |

请使用键盘，不要接手柄；不要在同一台电脑上运行两份游戏。

## 构建

详细见 [docs/BUILDING.md](docs/BUILDING.md)。核心命令：

```powershell
# 1. 先准备 BepInEx 5.4.23.6 x86，并解压到 payload 目录
# 2. 编译插件（需要游戏 Managed DLL 和 BepInEx core）
.\plugin\build.ps1 -GameDir "D:\Steam\steamapps\common\Overcooked" -BepInExCoreDir ".\payload\BepInEx\core"
# 3. 编译桥接程序
.\bridge\build.ps1
# 4. 启动转发服务
cd relay
npm install
npm start
```

服务器地址、房间号、端口可通过 `launch.ini`/启动器参数配置，参考 [config/launch.ini.example](config/launch.ini.example)。

## 已知限制

- 这是非官方 Mod，需要从 Steam 启动；游戏更新或不同版本可能导致 Harmony 钩子失效。
- 联机模式下 DLC 菜单项被隐藏；想玩 DLC 需要双方都有对应 DLC 或另行适配。
- 当前输入同步没有帧锁/状态同步，网络延迟或帧率差异可能导致两个世界不完全一致；这是下一步要验证和解决的问题。
- 中转服务没有账号认证，只靠房间号配对；请使用不易猜到的房间号，并放在 TLS 反向代理后面，不要直接暴露在公网。
- 两人存档进度同步尚未内置；目前各自 Steam 云存档正常。
- 安装/卸载脚本会备份原有的 `BepInEx`、`winhttp.dll`、`doorstop_config.ini`、`.doorstop_version`、`steam_appid.txt`；如果你在安装后往 `BepInEx` 里加了别的 Mod，卸载会恢复安装前状态。

## 许可证与第三方

- 本仓库自有代码：MIT，见 [LICENSE](LICENSE)。
- BepInEx 5.4.23.6：LGPL-2.1（本仓库不包含 BepInEx 二进制；打包分发时请保留其许可证和版权声明）。
- `ws`：MIT（Node.js 转发服务的依赖，不随仓库分发）。
- 其他第三方组件见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)。

Overcooked / Overcooked! 是 Ghost Town Games / Team17 的作品；本项目与它们没有关联，也不包含任何游戏资源。
