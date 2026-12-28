# GrokTray

中文 | [English](README.en.md)

给 Windows 版 xAI Grok Bot 补上系统托盘：与 Grok Bot 双向伴随启停，关窗或最小化时缩到托盘而不是退出，隐藏久了自动回收内存。外置运行，不改 Grok Bot 的任何文件。

**仅支持 Windows 10 / 11**（需要 .NET Framework 4.8，Windows 10 1903+ 与 Windows 11 自带）。已在 Windows 11 + Grok Bot 1.15.1 环境下验证。界面语言自动跟随系统（中文/英文）。

![托盘菜单](docs/menu-zh.png)

## 功能特性

- **双向同生共死（单退 Bot 除外）**：直接启动 GrokTray 会自动拉起 Grok Bot；选中 **设置 → 登录 Windows 时 → 等 Grok Bot 打开再出现** 后，从任意入口打开 Grok Bot 时托盘会自动挂载；点击 **全部退出** 会连同 Grok Bot 一并退出；点击 **退出 Grok Bot** 或按 Ctrl+Q 则只退出 Grok Bot、保留托盘图标。
- **单击托盘图标**：Grok Bot 在最前面时隐藏；否则显示并前置；未运行时直接启动 Grok Bot。
- **隐藏到托盘**：拦截窗口关闭按钮（✕）、Alt+F4 与 Ctrl+W，改为隐藏到托盘而非退出（Ctrl+Q 仍为真正退出）。
- **点击最小化直接隐藏**：拦截最小化按钮直接隐藏，不播放系统最小化动画，再次打开更迅速；Win+↓ 等其他最小化方式同样会隐藏到托盘。
- **右键托盘菜单**：显示版本与运行状态，提供显示/隐藏/启动、释放内存（附当前占用）、设置、退出 Grok Bot 和全部退出。释放内存和改设置时菜单保持展开。
- **Windows 11 设计风格**：跟随系统的浅色、深色与高对比度主题，以及各显示器的缩放比例；Grok Bot 未运行时托盘图标自动变灰。
- **后台内存回收**：窗口隐藏满 10 分钟（时间可配置，设为 0 关闭）后自动释放 Grok Bot 的工作集（实测内存占用从约 1.2 GB 降至约 70 MB；再次显示窗口时可能有短暂换页）。
- **轻量**：发现与退出监控均基于系统事件（`WinEventHook` + 进程句柄等待），空闲 0 轮询；低级鼠标与键盘钩子仅在窗口可见或处于前台时按需挂载。
- **跟得上 Grok Bot 更新**：Grok Bot 换了安装目录会自动跟过去；更新中程序文件暂时缺失时最多等 60 秒再启动；标题或按钮布局变了，仍能认出主窗口和关闭按钮。
- **安全状态恢复**：执行 `--exit-tray-only`、未完成退出的异常中断或系统注销/关机时，会自动先恢复并显示所有被隐藏的窗口。

## 安装

### 下载预编译版本

1. 从 [GitHub Releases](https://github.com/incredible404-rgb/GrokBot-tray/releases) 下载最新的 `GrokTray-v*-win-x64.zip`。
2. 解压到固定目录（如 `%LOCALAPPDATA%\Programs\GrokTray`）。
3. 运行 `GrokTray.exe`。

> 提示：exe 没有数字签名，首次运行可能弹出 Windows SmartScreen 提示，点击“更多信息”→“仍要运行”即可。

### 从源码构建

需要 PowerShell 7（`pwsh`）。构建脚本调用 Windows 系统自带的 64 位 .NET Framework C# 编译器（`csc.exe`），无需安装 .NET SDK。

```powershell
pwsh -NoProfile -File .\build.ps1
```

构建产物 `GrokTray.exe` 与 `GrokTray.exe.config` 生成在脚本同目录。若同一目录的 GrokTray 正在运行，脚本会先让它退出。本机装有 Grok Bot 时，脚本会把它的图标嵌进自己编译的 exe；加 `-NoIcon` 可跳过。Release 中的程序用 `-NoIcon` 构建。托盘图标始终从本机安装的 Grok Bot 读取。

## 使用与设置

### 托盘操作与快捷键

- **单击托盘图标**：切换窗口显隐；未运行时启动 Grok Bot。
- **✕ / Alt+F4 / Ctrl+W**：隐藏窗口到托盘。✕ 与 Alt+F4 共用 **设置 → 关闭窗口** 开关，Ctrl+W 单独一个开关。
- **Ctrl+Q**：直接退出 Grok Bot。
- **再次运行 GrokTray.exe**：直接唤出并前置已有的 Grok Bot 窗口，不会启动第二个托盘图标。

### 命令行参数

- 无参数：启动托盘；若 Grok Bot 尚未运行则自动启动它并显示窗口。GrokTray 已在运行时，唤出并前置 Grok Bot（未运行则启动）。
- `--watch`：静默伴随监听模式。Grok Bot 尚未运行时不启动 Grok Bot、也不显示托盘图标，仅以系统窗口事件零轮询待命；一旦从任意入口打开 Grok Bot 即自动显示托盘并接管。若已有实例在运行则静默退出。
- `--autostart`：开机静默启动模式。GrokTray 尚未运行时：Grok Bot 未运行则启动它，窗口出现后自动隐藏到托盘；Grok Bot 已在运行则不改变其窗口状态。GrokTray 已在运行时，等同于再次运行 GrokTray.exe，会唤出 Grok Bot。
- `--exit`：请求运行中的实例连同 Grok Bot 一并安全退出（最长等待 15 秒）。退出码：`0`（成功退出）、`1`（未发现运行中的实例）、`2`（超时未退出）。
- `--exit-tray-only`：仅退出托盘实例而不关闭 Grok Bot（退出前自动恢复被隐藏的窗口，供重编译或升级脚本使用）。退出码同 `--exit`。
- `--probe`：只读诊断模式。列出 Grok Bot 的全部窗口（类名、标题、样式），并输出主窗口识别结果、DPI 与标题栏按钮的命中测试结果，不建立托盘、不修改窗口状态。诊断结果写入 `%APPDATA%\GrokTray\probe.txt`。退出码：`0`（找到窗口）、`1`（出错）、`2`（未找到窗口）。
- 其他未知或多参数：拒绝执行并返回退出码 `64`。

### 配置文件

配置文件位于 `%APPDATA%\GrokTray\settings.ini`（首次运行自动生成；手动修改后需重启 GrokTray 生效）：

```ini
minimizeToTray=true
closeToTray=true
ctrlWToTray=true
closeDetect=auto
trimAfterMinutes=10
language=auto
botPath=
botArgs=
```

- `minimizeToTray`（布尔值）：最小化按钮及快捷键是否隐藏到托盘。默认：`true`。
- `closeToTray`（布尔值）：关闭按钮（✕）及 Alt+F4 是否隐藏到托盘。默认：`true`。
- `ctrlWToTray`（布尔值）：Ctrl+W 是否隐藏到托盘（独立于关闭按钮开关）。默认：`true`。
- `closeDetect`（`auto` | `hittest` | `geometry`）：关闭按钮判定方式。`auto` 先问窗口光标下是哪个按钮；只有窗口完全不报告关闭按钮时，才按右上角位置判断。默认：`auto`。
- `trimAfterMinutes`（整数）：窗口隐藏后释放 Grok Bot 内存的等待时间（分钟）。设为 `0` 关闭该功能。默认：`10`。
- `language`（`auto` | `zh` | `en`）：界面语言。默认：`auto`。
- `botPath`（字符串）：自定义 `Grok Bot.exe` 的绝对路径。留空时按注册表（`HKCU` / `HKLM` 的 `grokbot` shell open 命令）与默认安装路径（`%LOCALAPPDATA%\Programs`、`%ProgramFiles%`）自动探测，Grok Bot 换位置后会重新查找。
- `botArgs`（字符串）：GrokTray 拉起 `Grok Bot.exe` 时附加的命令行参数（例如 `--force-renderer-accessibility`，供 UI Automation / 辅助工具读取 Electron 页面）。默认留空。

保存设置时，注释和 GrokTray 不认识的键会原样保留。

运行日志记录于 `%APPDATA%\GrokTray\grok-tray.log`。超过 1 MiB 后改名为 `grok-tray.log.old`，再从新文件写起。

**设置 → 登录 Windows 时** 有三个选项，写入注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `GrokTray` 值：
- **什么都不做**：删除该值。
- **等 Grok Bot 打开再出现**：以 `GrokTray.exe --watch` 登录待命（不启动 Grok Bot、不显示图标），打开 Grok Bot 时自动挂载。
- **启动 Grok Bot 并藏到托盘**：以 `GrokTray.exe --autostart` 在登录时直接启动 Grok Bot 并隐藏到托盘。

## 工作原理

GrokTray 采用外置伴侣进程方案，不修改 Grok Bot 安装目录或 `app.asar`，不向其注入 DLL，Grok Bot 可照常自动更新。

- **窗口追踪**：通过 `WinEventHook` 与 `EnumWindows` 识别 Grok Bot 的顶层窗口并校验可执行文件路径，优先选标题以 `Grok Bot` 开头的，没有时接受可缩放、可最小化的主窗口；借助系统窗口事件与进程等待事件监控启停，空闲全程无定时器轮询。
- **按需挂载钩子**：低级鼠标钩子仅在 Grok Bot 窗口可见且未最小化时挂载；低级键盘钩子仅在 Grok Bot 处于前台时挂载。其余时间不占用系统钩子资源，不影响整机输入。
- **瞬时隐藏**：拦截最小化按钮直接调用 `SW_HIDE`，省去 Windows 窗口最小化与还原动画，隐藏与重新呼出更快。
- **工作集回收**：隐藏满指定时长后，对每个 Grok Bot 进程调用 `EmptyWorkingSet`，把工作集从物理内存中换出；再次使用窗口时由 Windows 按需换回。

## 使用局限

- 通过任务栏缩略图右键“关闭窗口”、任务栏右键菜单关闭或外部系统指令（`SC_CLOSE` / `WM_CLOSE`）等途径，无法被本方案的外部输入钩子拦截，Grok Bot 仍会真正退出。
- 作为外置伴侣程序，静默自启动（`--autostart`）时无法保证主窗口一帧都不闪现。
- 使用 `taskkill /F` 强制终止托盘程序将无法执行退出清理逻辑，被隐藏的窗口不会自动恢复。建议使用 `GrokTray.exe --exit` 正常退出，或直接再次启动 Grok Bot 唤出主窗口。

## 卸载

1. 在托盘菜单中选择 **设置 → 登录 Windows 时 → 什么都不做**。
2. 点击 **全部退出**（或运行 `GrokTray.exe --exit`）。
3. 删除 GrokTray 程序所在目录。
4. （可选）删除 `%APPDATA%\GrokTray\` 配置与日志目录。

## 免责声明

GrokTray 为第三方非官方开源项目，与 xAI 无任何关联，亦未获得 xAI 的认可或赞助。Grok 是 xAI 的商标。

## 许可证

本项目基于 [MIT 许可证](LICENSE) 开源。
