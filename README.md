# GrokTray

中文 | [English](README.en.md)

> **使用情景与用途**：在 Windows 上使用 xAI Grok Bot 桌面客户端、希望点关闭或最小化时缩到系统托盘后台常驻而非直接退出时使用——从外部为 Grok Bot 补齐系统托盘图标、开机静默隐藏与后台内存自动回收，不修改原程序文件。

**仅支持 Windows 10 / 11**（需要 .NET Framework 4.8，Windows 10 1903+ 与 Windows 11 自带）。已在 Windows 11 + Grok Bot 0.79.2 环境下验证。界面语言自动跟随系统（中文/英文）。

![托盘菜单](docs/menu-zh.png)

## 功能特性

- **单击托盘图标**：Grok Bot 在最前面时隐藏；否则显示并前置；未运行时直接启动 Grok Bot。
- **隐藏到托盘**：拦截窗口关闭按钮（✕）、Alt+F4 与 Ctrl+W，改为隐藏到托盘而非退出（Ctrl+Q 仍为真正退出）。
- **点击最小化直接隐藏**：拦截最小化按钮直接隐藏，不播放系统最小化动画，再次打开更迅速；Win+↓ 等其他最小化方式同样会隐藏到托盘。
- **右键托盘菜单**：顶部状态行（版本、运行状态、内存占用）、显示/隐藏、立即释放 Grok Bot 内存、各项拦截开关、开机自启、退出 Grok Bot 以及退出托盘程序。
- **Windows 11 设计风格**：自动跟随系统浅色/深色模式；Grok Bot 未运行时托盘图标自动变灰。
- **后台内存回收**：窗口隐藏满 10 分钟（时间可配置，设为 0 关闭）后自动释放 Grok Bot 的工作集（实测内存占用从约 1.2 GB 降至约 70 MB；再次显示窗口时可能有短暂换页）。
- **轻量**：Grok Bot 运行期间不轮询，空闲 CPU 占用接近 0；低级鼠标与键盘钩子仅在 Grok Bot 窗口可见或处于前台时按需挂载，其余时间不影响系统输入。
- **安全状态恢复**：退出托盘程序、执行 `--exit` 或系统注销/关机时，会自动先恢复并显示所有被隐藏的窗口。

## 安装

### 下载预编译版本

1. 从 [GitHub Releases](https://github.com/incredible404-rgb/grok-tray/releases) 下载最新的 `GrokTray-v*-win-x64.zip`。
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
- **✕ / Alt+F4 / Ctrl+W**：隐藏窗口到托盘。✕ 与 Alt+F4 共用菜单里的 **关闭窗口时隐藏到托盘（不退出）** 开关，Ctrl+W 单独一个开关。
- **Ctrl+Q**：直接退出 Grok Bot。
- **再次运行 GrokTray.exe**：直接唤出并前置已有的 Grok Bot 窗口，不会启动第二个托盘图标。

### 命令行参数

- `--autostart`（别名 `--hide-on-start`）：静默启动。GrokTray 尚未运行时：Grok Bot 未运行则启动它，窗口出现后自动隐藏到托盘；Grok Bot 已在运行则不改变其窗口状态。GrokTray 已在运行时，等同于再次运行 GrokTray.exe，会唤出 Grok Bot。
- `--exit`：让常驻托盘实例安全退出（先恢复所有被隐藏的窗口，再卸载钩子）。退出码：`0`（成功退出）、`1`（未发现运行中的实例）、`2`（5 秒内未完成退出）。
- `--probe`：只读诊断模式。输出 Grok Bot 窗口识别结果、DPI 与标题栏按钮的命中测试结果，不建立托盘、不修改窗口状态。诊断结果写入 `%APPDATA%\GrokTray\probe.txt`。退出码：`0`（找到窗口）、`1`（出错）、`2`（未找到窗口）。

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
```

- `minimizeToTray`（布尔值）：最小化按钮及快捷键是否隐藏到托盘。默认：`true`。
- `closeToTray`（布尔值）：关闭按钮（✕）及 Alt+F4 是否隐藏到托盘。默认：`true`。
- `ctrlWToTray`（布尔值）：Ctrl+W 是否隐藏到托盘（独立于关闭按钮开关）。默认：`true`。
- `closeDetect`（`auto` | `hittest` | `geometry`）：关闭按钮判定方式。默认：`auto`。
- `trimAfterMinutes`（整数）：窗口隐藏后释放 Grok Bot 内存的等待时间（分钟）。设为 `0` 关闭该功能。默认：`10`。
- `language`（`auto` | `zh` | `en`）：界面语言。默认：`auto`。
- `botPath`（字符串）：自定义 `Grok Bot.exe` 的绝对路径。留空时按注册表（`HKCU` / `HKLM` 的 `grokbot` shell open 命令）与默认安装路径（`%ProgramFiles%`、`%LOCALAPPDATA%\Programs`）自动探测。

运行日志记录于 `%APPDATA%\GrokTray\grok-tray.log`（下次写入超过 1 MiB 时自动清空重写）。

“开机自启”可在托盘右键菜单中直接勾选，程序会写入或删除注册表 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 下的 `GrokTray` 值，开机时以 `GrokTray.exe --autostart` 运行。

## 工作原理

GrokTray 采用外置伴侣进程方案，不修改 Grok Bot 安装目录或 `app.asar`，不向其注入 DLL，Grok Bot 可照常自动更新。

- **窗口追踪**：通过 `EnumWindows` 与可执行文件路径匹配识别 Grok Bot 顶层窗口；完成窗口与进程缓存后，借助系统进程等待事件监控退出，运行期间无需轮询。
- **按需挂载钩子**：低级鼠标钩子仅在 Grok Bot 窗口可见且未最小化时挂载；低级键盘钩子仅在 Grok Bot 处于前台时挂载。其余时间不占用系统钩子资源，不影响整机输入。
- **瞬时隐藏**：拦截最小化按钮直接调用 `SW_HIDE`，省去 Windows 窗口最小化与还原动画，隐藏与重新呼出更快。
- **工作集回收**：隐藏满指定时长后，对每个 Grok Bot 进程调用 `EmptyWorkingSet`，把工作集从物理内存中换出；再次使用窗口时由 Windows 按需换回。

## 使用局限

- 通过任务栏缩略图右键“关闭窗口”、任务栏右键菜单关闭或外部系统指令（`SC_CLOSE` / `WM_CLOSE`）等途径，无法被本方案的外部输入钩子拦截，Grok Bot 仍会真正退出。
- 作为外置伴侣程序，静默自启动（`--autostart`）时无法保证主窗口一帧都不闪现。
- 使用 `taskkill /F` 强制终止托盘程序将无法执行退出清理逻辑，被隐藏的窗口不会自动恢复。建议使用 `GrokTray.exe --exit` 正常退出，或直接再次启动 Grok Bot 唤出主窗口。

## 卸载

1. 在托盘菜单中取消勾选 **开机自启（静默启动到托盘）**。
2. 点击 **退出托盘程序**（会自动恢复当前被隐藏的 Grok Bot 窗口）。
3. 删除 GrokTray 程序所在目录。
4. （可选）删除 `%APPDATA%\GrokTray\` 配置与日志目录。

## 免责声明

GrokTray 为第三方非官方开源项目，与 xAI 无任何关联，亦未获得 xAI 的认可或赞助。Grok 是 xAI 的商标。

## 许可证

本项目基于 [MIT 许可证](LICENSE) 开源。
