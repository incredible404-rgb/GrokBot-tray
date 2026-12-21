using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.ComponentModel;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

internal enum CommandKind { Run, ExitAll, ExitTrayOnly, Probe }
internal enum StartupMode { LaunchVisible, LaunchHidden, Watch }
internal enum CloseDetectMode { Auto, HitTest, Geometry }
internal enum UiLanguage { Auto, Zh, En }
internal enum LoginMode { Off, Watch, Autostart }

internal static class Program
{
    internal static readonly string DataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GrokTray");
    internal const string WakeName = @"Local\GrokTray.ShowWindow";
    internal const string ExitName = @"Local\GrokTray.Exit";
    internal const string ExitTrayOnlyName = @"Local\GrokTray.ExitTrayOnly";
    internal const string InstanceName = @"Local\GrokTray.SingleInstance";
    internal static Settings Config;

    [STAThread]
    private static void Main(string[] args)
    {
        Native.EnableDpi();
        Directory.CreateDirectory(DataDir);
        CommandKind command;
        StartupMode startupMode;
        string cliError;
        if (!ParseArgs(args, out command, out startupMode, out cliError))
        {
            Log.Write(cliError);
            Environment.ExitCode = 64;
            return;
        }
        if (command == CommandKind.ExitAll) { Environment.ExitCode = ExitRunningInstance(ExitName, 15); return; }
        if (command == CommandKind.ExitTrayOnly) { Environment.ExitCode = ExitRunningInstance(ExitTrayOnlyName, 5); return; }
        bool probe = command == CommandKind.Probe;
        Log.Enabled = !probe;
        Config = new Settings();
        Strings.Init(Config.Language);
        BotLocator.Init(Config.BotPathOverride);
        if (probe)
        {
            try { Probe(); }
            catch (Exception ex) { File.WriteAllText(Path.Combine(DataDir, "probe.txt"), ex.ToString(), Encoding.UTF8); Environment.ExitCode = 1; }
            return;
        }
        bool created;
        using (Mutex mutex = new Mutex(true, InstanceName, out created))
        {
            if (!created)
            {
                if (startupMode == StartupMode.Watch)
                {
                    Log.Write("Watch instance already running");
                    return;
                }
                Native.AllowSetForegroundWindow(-1); // ASFW_ANY: transfer foreground permission before waking the owner.
                // The mutex can precede creation of the event during the first instance's startup.
                for (int i = 0; i < 30; i++)
                {
                    try { using (EventWaitHandle wake = EventWaitHandle.OpenExisting(WakeName)) wake.Set(); return; }
                    catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(100); }
                }
                Log.Write("Could not notify existing instance");
                return;
            }
            TrayContext context = null;
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
                {
                    Log.Write("UI exception: " + e.Exception);
                    if (context != null) context.Shutdown(true);
                    Application.Exit();
                };
                AppDomain.CurrentDomain.UnhandledException += delegate(object sender, UnhandledExceptionEventArgs e)
                {
                    Log.Write("Unhandled exception: " + e.ExceptionObject);
                    if (context != null)
                    {
                        context.EmergencyRestore();
                        context.DispatchShutdown();
                    }
                };
                using (context = new TrayContext(startupMode)) Application.Run(context);
            }
            catch (Exception ex)
            {
                Log.Write("Startup error: " + ex);
                if (context != null) context.Shutdown(true);
                MessageBox.Show(ex.Message, "GrokTray", MessageBoxButtons.OK, MessageBoxIcon.Error);
                Environment.ExitCode = 1;
            }
            finally { mutex.ReleaseMutex(); }
        }
    }

    private static bool ParseArgs(string[] args, out CommandKind command, out StartupMode startupMode, out string error)
    {
        command = CommandKind.Run;
        startupMode = StartupMode.LaunchVisible;
        error = null;
        if (args == null || args.Length == 0) return true;
        if (args.Length > 1)
        {
            error = "Too many arguments (" + args.Length + "); accepted: --autostart, --watch, --exit, --exit-tray-only, --probe";
            return false;
        }
        switch (args[0])
        {
            case "--autostart": command = CommandKind.Run; startupMode = StartupMode.LaunchHidden; return true;
            case "--watch": command = CommandKind.Run; startupMode = StartupMode.Watch; return true;
            case "--exit": command = CommandKind.ExitAll; return true;
            case "--exit-tray-only": command = CommandKind.ExitTrayOnly; return true;
            case "--probe": command = CommandKind.Probe; return true;
            default:
                error = "Unknown argument: " + args[0] + "; accepted: --autostart, --watch, --exit, --exit-tray-only, --probe";
                return false;
        }
    }

    // Exit codes: 0 = the running instance exited, 1 = no instance to exit, 2 = timed out.
    private static int ExitRunningInstance(string eventName, int timeoutSeconds)
    {
        try { using (Mutex existing = Mutex.OpenExisting(InstanceName)) { } }
        catch (WaitHandleCannotBeOpenedException) { Log.Write("Exit request: no running instance"); return 1; }
        catch (UnauthorizedAccessException) { Log.Write("Exit request: instance is not accessible"); return 1; }
        try { using (EventWaitHandle request = EventWaitHandle.OpenExisting(eventName)) request.Set(); }
        catch (WaitHandleCannotBeOpenedException) { Log.Write("Exit request: running instance has no handler for " + eventName); return 1; }
        DateTime deadline = DateTime.UtcNow.AddSeconds(timeoutSeconds);
        while (DateTime.UtcNow < deadline)
        {
            try
            {
                using (Mutex probe = Mutex.OpenExisting(InstanceName))
                {
                    if (probe.WaitOne(0)) { probe.ReleaseMutex(); Log.Write("Exit request: instance exited (" + eventName + ")"); return 0; }
                }
            }
            catch (WaitHandleCannotBeOpenedException) { Log.Write("Exit request: instance exited (" + eventName + ")"); return 0; }
            Thread.Sleep(100);
        }
        Log.Write("Exit request timed out after " + timeoutSeconds + "s (" + eventName + ")");
        return 2;
    }

    private static void Probe()
    {
        WindowInfo w = BotWindows.Find(null);
        StringBuilder text = new StringBuilder();
        text.AppendLine("GrokTray probe (read-only)");
        text.AppendLine("Time: " + DateTime.Now.ToString("O"));
        text.AppendLine("Bot path: " + (BotLocator.ImagePath == null ? "not found" : BotLocator.ImagePath) + " (" + BotLocator.Source + ")");

        if (w == null) text.AppendLine("Main window: not found");
        else
        {
            Native.RECT rect;
            Native.GetWindowRect(w.Handle, out rect);
            Native.RECT visible = BotWindows.VisibleRect(w.Handle, rect);
            uint dpi = Native.Dpi(w.Handle);
            int x = visible.Right - (int)Math.Round(23 * dpi / 96.0);
            int y = visible.Top + (int)Math.Round(25.5 * dpi / 96.0);
            IntPtr hit;
            bool ok = Native.HitTest(w.Handle, new Native.POINT(x, y), out hit);
            text.AppendLine("PID: " + w.Pid);
            text.AppendLine("HWND: " + BotWindows.Hex(w.Handle));
            text.AppendLine("Title: " + BotWindows.Title(w.Handle));
            text.AppendLine("Class: " + BotWindows.Class(w.Handle));
            text.AppendLine(string.Format("Rect: left={0}, top={1}, right={2}, bottom={3}", rect.Left, rect.Top, rect.Right, rect.Bottom));
            text.AppendLine("Visible: " + Native.IsWindowVisible(w.Handle));
            text.AppendLine("Minimized: " + Native.IsIconic(w.Handle));
            text.AppendLine("Maximized: " + Native.IsZoomed(w.Handle));
            text.AppendLine("DPI: " + dpi);
            text.AppendLine(string.Format("Estimated close center: x={0}, y={1}", x, y));
            text.AppendLine("WM_NCHITTEST: " + (ok ? hit.ToInt64().ToString(CultureInfo.InvariantCulture) : "timeout/failed (Win32=" + Marshal.GetLastWin32Error() + ")"));
            x = visible.Right - (int)Math.Round(2.5 * 46 * dpi / 96.0);
            ok = Native.HitTest(w.Handle, new Native.POINT(x, y), out hit);
            text.AppendLine(string.Format("Estimated minimize center: x={0}, y={1}", x, y));
            text.AppendLine("Minimize WM_NCHITTEST: " + (ok ? hit.ToInt64().ToString() : "timeout/failed"));
            if (!Native.IsWindowVisible(w.Handle) || Native.IsIconic(w.Handle)) text.AppendLine("Note: hidden/minimized window; hit tests may be meaningless; no state change performed.");
            w.Dispose();
            if (Native.IsIconic(w.Handle)) text.AppendLine("Note: minimized-window rect and hit-test describe the current minimized state; no restore was performed.");
        }
        File.WriteAllText(Path.Combine(DataDir, "probe.txt"), text.ToString(), Encoding.UTF8);
        if (w == null) Environment.ExitCode = 2;
    }
}

internal static class Log
{
    private static readonly object Gate = new object();
    internal static bool Enabled = true;
    internal static void Write(string message)
    {
        if (!Enabled) return;
        try
        {
            lock (Gate)
            {
                string path = Path.Combine(Program.DataDir, "grok-tray.log");
                string line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff") + " " + message + Environment.NewLine;
                if (File.Exists(path) && new FileInfo(path).Length + Encoding.UTF8.GetByteCount(line) > 1024 * 1024)
                    File.WriteAllText(path, "", Encoding.UTF8);
                File.AppendAllText(path, line, Encoding.UTF8);
            }
        }
        catch { /* Logging must not prevent restoring a hidden application during shutdown. */ }
    }
}

internal sealed class Settings
{
    internal volatile bool Minimize = true;
    internal volatile bool Close = true;
    internal volatile bool CtrlW = true;
    internal CloseDetectMode CloseDetect = CloseDetectMode.Auto;
    internal int TrimAfterMinutes = 10;
    internal string BotPathOverride = "";
    internal string BotArgs = "";
    internal UiLanguage Language = UiLanguage.Auto;
    private readonly string path = Path.Combine(Program.DataDir, "settings.ini");
    internal Settings()
    {
        if (!File.Exists(path)) return;
        try
        {
            foreach (string line in File.ReadAllLines(path))
            {
                int split = line.IndexOf('=');
                if (split < 0) continue;
                string key = line.Substring(0, split).Trim();
                string value = line.Substring(split + 1).Trim();
                switch (key)
                {
                    case "trimAfterMinutes":
                        int minutes;
                        if (int.TryParse(value, out minutes) && minutes >= 0 && minutes <= 525600) TrimAfterMinutes = minutes;
                        else Log.Write("Invalid trimAfterMinutes in settings.ini: " + value + " (expected 0..525600)");
                        break;
                    case "closeDetect":
                        CloseDetectMode detect;
                        if (TryParseCloseDetect(value, out detect)) CloseDetect = detect;
                        else Log.Write("Invalid closeDetect in settings.ini: " + value + " (accepted: auto, hittest, geometry)");
                        break;
                    case "language":
                        UiLanguage lang;
                        if (TryParseLanguage(value, out lang)) Language = lang;
                        else Log.Write("Invalid language in settings.ini: " + value + " (accepted: auto, zh, en)");
                        break;
                    case "botPath":
                        if (value.Length > 0) BotPathOverride = value;
                        break;
                    case "botArgs":
                        if (value.Length > 0) BotArgs = value;
                        break;
                    case "minimizeToTray":
                        bool minVal;
                        if (TryParseBoolSetting(key, value, out minVal)) Minimize = minVal;
                        break;
                    case "closeToTray":
                        bool closeVal;
                        if (TryParseBoolSetting(key, value, out closeVal)) Close = closeVal;
                        break;
                    case "ctrlWToTray":
                        bool ctrlWVal;
                        if (TryParseBoolSetting(key, value, out ctrlWVal)) CtrlW = ctrlWVal;
                        break;
                    default:
                        Log.Write("Unknown setting key in settings.ini: " + key);
                        break;
                }
            }
        }
        catch (Exception ex) { Log.Write("Read settings: " + ex.Message); }
    }
    private static bool TryParseBoolSetting(string key, string value, out bool parsed)
    {
        if (bool.TryParse(value, out parsed)) return true;
        Log.Write("Invalid boolean for " + key + " in settings.ini: " + value + " (accepted: true, false)");
        return false;
    }
    private static bool TryParseCloseDetect(string raw, out CloseDetectMode mode)
    {
        switch (raw)
        {
            case "auto": mode = CloseDetectMode.Auto; return true;
            case "hittest": mode = CloseDetectMode.HitTest; return true;
            case "geometry": mode = CloseDetectMode.Geometry; return true;
            default: mode = CloseDetectMode.Auto; return false;
        }
    }
    private static bool TryParseLanguage(string raw, out UiLanguage lang)
    {
        switch (raw)
        {
            case "auto": lang = UiLanguage.Auto; return true;
            case "zh": lang = UiLanguage.Zh; return true;
            case "en": lang = UiLanguage.En; return true;
            default: lang = UiLanguage.Auto; return false;
        }
    }
    internal static string FormatCloseDetect(CloseDetectMode mode)
    {
        switch (mode)
        {
            case CloseDetectMode.Auto: return "auto";
            case CloseDetectMode.HitTest: return "hittest";
            case CloseDetectMode.Geometry: return "geometry";
            default: throw new ArgumentOutOfRangeException("mode", mode, "Unsupported CloseDetectMode");
        }
    }
    internal static string FormatLanguage(UiLanguage lang)
    {
        switch (lang)
        {
            case UiLanguage.Auto: return "auto";
            case UiLanguage.Zh: return "zh";
            case UiLanguage.En: return "en";
            default: throw new ArgumentOutOfRangeException("lang", lang, "Unsupported UiLanguage");
        }
    }
    internal void Save()
    {
        try
        {
            File.WriteAllLines(path, new string[] {
                "minimizeToTray=" + Minimize.ToString().ToLowerInvariant(),
                "closeToTray=" + Close.ToString().ToLowerInvariant(),
                "ctrlWToTray=" + CtrlW.ToString().ToLowerInvariant(),
                "closeDetect=" + FormatCloseDetect(CloseDetect),
                "trimAfterMinutes=" + TrimAfterMinutes,
                "language=" + FormatLanguage(Language),
                "botPath=" + BotPathOverride,
                "botArgs=" + BotArgs }, Encoding.UTF8);
        }
        catch (Exception ex) { Log.Write("Save settings: " + ex.Message); }
    }
}

internal static class BotLocator
{
    internal static string ImagePath;
    internal static string Source = "not found";
    internal const string ExecutableName = "Grok Bot.exe";
    private const string CommandKey = @"Software\Classes\grokbot\shell\open\command";

    internal static void Init(string overridePath)
    {
        if (!string.IsNullOrEmpty(overridePath))
        {
            if (File.Exists(overridePath)) { ImagePath = overridePath; Source = "settings botPath"; }
            else Log.Write("botPath from settings.ini does not exist: " + overridePath + "; continuing with probes");
        }
        if (ImagePath == null) TryRegistry(Registry.CurrentUser, "HKCU");
        if (ImagePath == null) TryRegistry(Registry.LocalMachine, "HKLM");
        if (ImagePath == null) TryFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Grok Bot\Grok Bot.exe"), "%ProgramFiles%");
        if (ImagePath == null) TryFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Grok Bot\Grok Bot.exe"), "LocalAppData Programs");
    }
    private static void TryFile(string path, string label)
    {
        if (File.Exists(path)) { ImagePath = path; Source = label; }
    }
    private static void TryRegistry(RegistryKey root, string label)
    {
        try
        {
            using (RegistryKey key = root.OpenSubKey(CommandKey))
            {
                string command = key == null ? null : key.GetValue(null) as string;
                if (string.IsNullOrEmpty(command)) return;
                int first = command.IndexOf('"');
                int last = first < 0 ? -1 : command.IndexOf('"', first + 1);
                if (last <= first + 1) { Log.Write("Unquoted " + label + " shell command ignored: " + command); return; }
                string path = command.Substring(first + 1, last - first - 1);
                if (File.Exists(path)) { ImagePath = path; Source = label + " grokbot shell"; }
                else Log.Write(label + " grokbot shell path does not exist: " + path);
            }
        }
        catch (Exception ex) { Log.Write("Read " + label + " shell command: " + ex.Message); }
    }
    internal static bool Matches(string imagePath)
    {
        if (ImagePath != null) return string.Equals(imagePath, ImagePath, StringComparison.OrdinalIgnoreCase);
        return string.Equals(Path.GetFileName(imagePath), ExecutableName, StringComparison.OrdinalIgnoreCase);
    }
}

// One string table for all user-visible text; zh when the OS UI culture or settings.ini asks for it.
internal static class Strings
{
    private static bool zh;
    internal static void Init(UiLanguage language)
    {
        switch (language)
        {
            case UiLanguage.Zh: zh = true; break;
            case UiLanguage.En: zh = false; break;
            case UiLanguage.Auto: zh = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh"; break;
            default: throw new ArgumentOutOfRangeException("language", language, "Unsupported UiLanguage");
        }
    }
    internal static string ShowBot { get { return zh ? "显示 Grok Bot" : "Show Grok Bot"; } }
    internal static string HideToTray { get { return zh ? "隐藏到托盘" : "Hide to tray"; } }
    internal static string FreeMemoryNow { get { return zh ? "立即释放 Grok Bot 内存" : "Free Grok Bot memory now"; } }
    internal static string MinimizeToTray { get { return zh ? "最小化时隐藏到托盘" : "Hide to tray when minimized"; } }
    internal static string CloseToTray { get { return zh ? "关闭窗口时隐藏到托盘（不退出）" : "Hide to tray on close (don't quit)"; } }
    internal static string CloseToTrayTip { get { return zh ? "包括点窗口右上角的 ✕ 和按 Alt+F4；Ctrl+Q 仍会真正退出" : "Covers the ✕ button and Alt+F4. Ctrl+Q still quits."; } }
    internal static string CtrlWToTray { get { return zh ? "Ctrl+W 也隐藏到托盘" : "Also hide on Ctrl+W"; } }
    internal static string TrimAfter(int minutes) { return zh ? "隐藏 " + minutes + " 分钟后释放 Grok Bot 内存" : "Free memory after " + minutes + " min hidden"; }
    internal static string WatchAtLogin { get { return zh ? "随 Grok Bot 自动挂载托盘" : "Auto-attach tray when Grok Bot starts"; } }
    internal static string WatchAtLoginTip { get { return zh ? "登录系统后后台静默待命（不启动 Grok Bot），打开 Grok Bot 时自动显示托盘" : "Waits silently after sign-in without launching Grok Bot; shows the tray whenever Grok Bot opens."; } }
    internal static string AutoStart { get { return zh ? "开机静默启动 Grok Bot 到托盘" : "Start Grok Bot at login (hidden in tray)"; } }
    internal static string QuitBot { get { return zh ? "退出 Grok Bot" : "Quit Grok Bot"; } }
    internal static string QuitBotTip { get { return zh ? "只退出 Grok Bot，保留托盘图标" : "Quits Grok Bot and keeps the tray icon."; } }
    internal static string ExitTray { get { return zh ? "退出托盘与 Grok Bot" : "Exit tray and Grok Bot"; } }
    internal static string Running { get { return zh ? "运行中" : "Running"; } }
    internal static string Hidden { get { return zh ? "已隐藏" : "Hidden"; } }
    internal static string NotRunning { get { return zh ? "未运行" : "Not running"; } }
    internal static string MemoryLabel { get { return zh ? "内存 " : "Memory "; } }
    internal static string TipRunning { get { return zh ? "Grok Bot · 运行中（单击隐藏/显示）" : "Grok Bot · Running (click to hide/show)"; } }
    internal static string TipHidden { get { return zh ? "Grok Bot · 已隐藏（单击显示）" : "Grok Bot · Hidden (click to show)"; } }
    internal static string TipNotRunning { get { return zh ? "Grok Bot · 未运行（单击启动）" : "Grok Bot · Not running (click to start)"; } }
    internal static string LaunchFailed(string detail) { return zh ? "无法启动 Grok Bot：" + detail : "Could not start Grok Bot: " + detail; }
    internal static string BotPathMissing { get { return zh ? "未找到 Grok Bot 安装路径，请在 settings.ini 的 botPath 指定 Grok Bot.exe。" : "Grok Bot was not found. Set botPath in settings.ini."; } }
}

internal sealed class WindowInfo : IDisposable
{
    internal readonly IntPtr Handle;
    internal readonly int Pid;
    internal readonly EventWaitHandle ProcessWait;
    private readonly object gate = new object();
    private bool disposed;
    internal WindowInfo(IntPtr handle, int pid, IntPtr process)
    {
        Handle = handle; Pid = pid;
        ProcessWait = new EventWaitHandle(false, EventResetMode.AutoReset);
        ProcessWait.SafeWaitHandle = new SafeWaitHandle(process, true);
    }
    internal bool Alive()
    {
        lock (gate) return !disposed && Native.WaitForSingleObject(ProcessWait.SafeWaitHandle, 0) == 258;
    }
    public void Dispose() { lock (gate) { if (!disposed) { disposed = true; ProcessWait.Dispose(); } } }
}

internal static class BotWindows
{
    internal const string WindowClass = "Chrome_WidgetWin_1";
    internal const string TitlePrefix = "Grok Bot";

    internal static bool TitleMatches(string title)
    {
        return title != null && title.StartsWith(TitlePrefix, StringComparison.OrdinalIgnoreCase);
    }

    internal static bool IsCandidateHandle(IntPtr hwnd)
    {
        return hwnd != IntPtr.Zero && Native.GetWindow(hwnd, 4) == IntPtr.Zero &&
               Class(hwnd) == WindowClass && TitleMatches(Title(hwnd));
    }

    internal static bool IsBotWindow(IntPtr hwnd)
    {
        if (!IsCandidateHandle(hwnd)) return false;
        uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
        IntPtr process = Native.OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return false;
        try
        {
            StringBuilder path = new StringBuilder(32768); int length = path.Capacity;
            return Native.QueryFullProcessImageName(process, 0, path, ref length) && BotLocator.Matches(path.ToString());
        }
        finally { Native.CloseHandle(process); }
    }

    internal static bool Valid(WindowInfo w)
    {
        if (w == null || !w.Alive() || !Native.IsWindow(w.Handle)) return false;
        uint pid; Native.GetWindowThreadProcessId(w.Handle, out pid);
        return pid == w.Pid;
    }
    internal static WindowInfo Find(WindowInfo cached)
    {
        if (Valid(cached)) return cached;
        List<WindowInfo> candidates = new List<WindowInfo>();
        Native.EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
        {
            if (!IsCandidateHandle(hwnd)) return true;
            uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
            IntPtr process = Native.OpenProcess(0x100000 | 0x1000, false, pid);
            if (process == IntPtr.Zero) return true;
            StringBuilder path = new StringBuilder(32768); int length = path.Capacity;
            if (Native.QueryFullProcessImageName(process, 0, path, ref length) && BotLocator.Matches(path.ToString()))
                candidates.Add(new WindowInfo(hwnd, (int)pid, process));
            else Native.CloseHandle(process);
            return true;
        }, IntPtr.Zero);
        if (candidates.Count == 1) return candidates[0];
        if (candidates.Count > 1)
        {
            WindowInfo exact = null;
            int exactCount = 0;
            foreach (WindowInfo w in candidates)
            {
                if (string.Equals(Title(w.Handle), TitlePrefix, StringComparison.OrdinalIgnoreCase))
                {
                    exact = w;
                    exactCount++;
                }
            }
            if (exactCount == 1)
            {
                foreach (WindowInfo w in candidates) if (w != exact) w.Dispose();
                return exact;
            }
            Log.Write("Ambiguous main window: " + candidates.Count + " candidates; interception paused");
        }
        foreach (WindowInfo w in candidates) w.Dispose();
        return null;
    }
    internal static string Title(IntPtr hwnd) { StringBuilder s = new StringBuilder(512); Native.GetWindowText(hwnd, s, s.Capacity); return s.ToString(); }
    internal static string Class(IntPtr hwnd) { StringBuilder s = new StringBuilder(256); Native.GetClassName(hwnd, s, s.Capacity); return s.ToString(); }
    internal static string Hex(IntPtr hwnd) { return "0x" + hwnd.ToInt64().ToString("X"); }
    internal static Native.RECT VisibleRect(IntPtr hwnd, Native.RECT rect)
    {
        // Maximized windows extend beyond the work area by the invisible resize border.
        if (Native.IsZoomed(hwnd))
        {
            Native.MONITORINFO info = new Native.MONITORINFO();
            info.Size = Marshal.SizeOf(typeof(Native.MONITORINFO));
            if (Native.GetMonitorInfo(Native.MonitorFromWindow(hwnd, 2), ref info)) return info.Work;
        }
        return rect;
    }
}

internal sealed class TrayContext : ApplicationContext
{
    private const string RunRegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValueName = "GrokTray";
    private readonly Settings settings = Program.Config;
    private readonly Control dispatcher = new Control();
    private readonly NotifyIcon tray = new NotifyIcon();
    private readonly ContextMenuStrip menu = new ContextMenuStrip();
    private readonly System.Windows.Forms.Timer monitor = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer startup = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer selfTrim = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer botTrim = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer revealWait = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer exitWait = new System.Windows.Forms.Timer();
    private readonly EventWaitHandle wake;
    private readonly RegisteredWaitHandle wakeRegistration;
    private readonly EventWaitHandle exitRequest;
    private readonly RegisteredWaitHandle exitRegistration;
    private readonly EventWaitHandle exitTrayOnlyRequest;
    private readonly RegisteredWaitHandle exitTrayOnlyRegistration;
    private RegisteredWaitHandle processRegistration;
    private RegisteredWaitHandle exitingRegistration;
    private WindowInfo exitingProcess;
    private readonly HookThread hooks;
    private readonly Native.WinEventProc eventCallback;
    private readonly List<IntPtr> discoveryHooks = new List<IntPtr>();
    private readonly List<IntPtr> processHooks = new List<IntPtr>();
    private readonly object hiddenGate = new object();
    private readonly List<WindowInfo> hidden = new List<WindowInfo>();
    private ToolStripMenuItem showItem, quitBotItem, statusItem, watchLoginItem, autoStartBotItem;
    private Font normalFont, boldFont, statusFont;
    private MenuRenderer renderer;
    private Icon botIcon, grayIcon;
    private IntPtr foregroundHook;
    private volatile WindowInfo current;
    private volatile bool bypass;
    private int stopped;
    private DateTime startupDeadline, hiddenSince;
    private bool pendingSilent, trimmedHidden, themeDirty = true, updatingMenu, dormant, exitTrayAfterBot;

    internal TrayContext(StartupMode mode)
    {
        Log.Write("Starting; mode=" + mode + "; closeDetect=" + Settings.FormatCloseDetect(settings.CloseDetect));
        Log.Write("Bot path: " + (BotLocator.ImagePath == null ? "not found (comparing process image name only)" : BotLocator.ImagePath) + "; source=" + BotLocator.Source);
        settings.Save();
        try
        {
            IntPtr dispatcherHandle = dispatcher.Handle;
            eventCallback = OnWinEvent;
            wake = new EventWaitHandle(false, EventResetMode.AutoReset, Program.WakeName);
            wakeRegistration = ThreadPool.RegisterWaitForSingleObject(wake, delegate { Dispatch(ShowBot); }, null, Timeout.Infinite, false);
            exitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitName);
            exitRegistration = ThreadPool.RegisterWaitForSingleObject(exitRequest, delegate { Dispatch(delegate { Log.Write("Exit requested by --exit"); RequestExitAll(); }); }, null, Timeout.Infinite, false);
            exitTrayOnlyRequest = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ExitTrayOnlyName);
            exitTrayOnlyRegistration = ThreadPool.RegisterWaitForSingleObject(exitTrayOnlyRequest, delegate { Dispatch(delegate { Log.Write("Tray-only exit requested by --exit-tray-only"); Shutdown(true); ExitThread(); }); }, null, Timeout.Infinite, false);
            hooks = new HookThread(settings, delegate { return current; }, delegate { return bypass || Volatile.Read(ref stopped) != 0; }, DispatchHide, DispatchLog,
                delegate { Dispatch(delegate { Shutdown(true); ExitThread(); }); });
            hooks.Start();
            foregroundHook = Native.SetWinEventHook(3, 3, IntPtr.Zero, eventCallback, 0, 0, 2);
            if (foregroundHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Foreground WinEvent hook failed");
            menu.Opening += delegate { EnsureMenu(); UpdateMenu(); };
            menu.Closed += delegate { ScheduleSelfTrim(5000); };
            menu.HandleCreated += delegate { int corner = 2; try { Native.DwmSetWindowAttribute(menu.Handle, 33, ref corner, 4); } catch (EntryPointNotFoundException) { } };
            try { if (BotLocator.ImagePath != null) botIcon = Icon.ExtractAssociatedIcon(BotLocator.ImagePath); } catch (Exception ex) { Log.Write("Icon: " + ex.Message); }
            if (botIcon == null) botIcon = (Icon)SystemIcons.Application.Clone();
            grayIcon = GrayIcon(botIcon);
            tray.Icon = botIcon; tray.ContextMenuStrip = menu;
            tray.MouseDown += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Right) { EnsureMenu(); UpdateMenu(); } };
            tray.MouseClick += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Toggle(); };
            tray.MouseDoubleClick += delegate { }; // NotifyIcon already delivered the first MouseClick.
            monitor.Interval = 3000; monitor.Tick += delegate { RefreshWindow(); };
            revealWait.Interval = 3000;
            revealWait.Tick += delegate { revealWait.Stop(); RevealBlockingQuitWindow(); };
            exitWait.Interval = 15000;
            exitWait.Tick += delegate
            {
                exitWait.Stop();
                revealWait.Stop();
                ClearExitingProcess();
                bool wasExitAll = exitTrayAfterBot;
                exitTrayAfterBot = false;
                bypass = false;
                Log.Write("Exit wait timed out (exitAll=" + wasExitAll + "); interception resumed");
                UpdateState();
            };
            selfTrim.Tick += delegate { selfTrim.Stop(); EnsureMenu(); TrimSelf(); };
            botTrim.Tick += delegate
            {
                botTrim.Stop();
                if (current != null && !Native.IsWindowVisible(current.Handle) && !trimmedHidden && settings.TrimAfterMinutes > 0)
                {
                    if ((DateTime.UtcNow - hiddenSince).TotalMinutes < settings.TrimAfterMinutes) ArmBotTrim();
                    else { trimmedHidden = true; TrimBot(); }
                }
            };
            startup.Interval = 300;
            startup.Tick += delegate
            {
                RefreshWindow();
                if (current != null) { if (pendingSilent) Hide(current, "silent startup"); CancelSilent(); }
                else if (DateTime.UtcNow >= startupDeadline) { CancelSilent(); Log.Write("Startup wait: no main window after 60s"); }
            };
            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.SessionEnded += OnSessionEnded;
            SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
            Application.ApplicationExit += OnApplicationExit;
            dormant = (mode == StartupMode.Watch);
            RefreshWindow();
            tray.Visible = !dormant;
            switch (mode)
            {
                case StartupMode.LaunchHidden:
                    if (current == null)
                    {
                        pendingSilent = StartBot();
                        startupDeadline = DateTime.UtcNow.AddSeconds(60);
                        if (pendingSilent) startup.Start();
                    }
                    break;
                case StartupMode.LaunchVisible:
                    if (current == null)
                    {
                        if (StartBot())
                        {
                            startupDeadline = DateTime.UtcNow.AddSeconds(60);
                            startup.Start();
                        }
                    }
                    else if (!Native.IsWindowVisible(current.Handle) || Native.IsIconic(current.Handle))
                    {
                        ShowKnown(current);
                    }
                    break;
                case StartupMode.Watch:
                    break;
                default:
                    throw new ArgumentOutOfRangeException("mode", mode, "Unsupported StartupMode");
            }
            ScheduleSelfTrim(3000);
        }
        catch { Shutdown(true); throw; }
    }
    private static Icon GrayIcon(Icon source)
    {
        using (Bitmap bitmap = source.ToBitmap())
        {
            for (int y = 0; y < bitmap.Height; y++) for (int x = 0; x < bitmap.Width; x++)
            { Color c = bitmap.GetPixel(x, y); int g = (c.R * 30 + c.G * 59 + c.B * 11) / 100; bitmap.SetPixel(x, y, Color.FromArgb(c.A, g, g, g)); }
            IntPtr icon = bitmap.GetHicon();
            try { using (Icon borrowed = Icon.FromHandle(icon)) return (Icon)borrowed.Clone(); }
            finally { Native.DestroyIcon(icon); }
        }
    }
    private void EnsureMenu()
    {
        if (showItem != null) return;
        normalFont = new Font(MenuFontFamily(), 9);
        boldFont = new Font(normalFont, FontStyle.Bold);
        statusFont = new Font(normalFont.FontFamily, 8);
        renderer = new MenuRenderer(); menu.Renderer = renderer; menu.Font = normalFont;
        menu.ShowImageMargin = true; menu.ShowCheckMargin = false;
        statusItem = new ToolStripMenuItem { Enabled = false, Font = statusFont };
        menu.Items.Add(statusItem); menu.Items.Add(new ToolStripSeparator());
        showItem = new ToolStripMenuItem(Strings.ShowBot, null, delegate
        {
            CancelSilent(); RefreshWindow(); WindowInfo w = current;
            if (w != null && Native.IsWindowVisible(w.Handle) && !Native.IsIconic(w.Handle)) Hide(w, "tray menu"); else ShowKnown(w);
        });
        showItem.Font = boldFont; menu.Items.Add(showItem);
        menu.Items.Add(new ToolStripMenuItem(Strings.FreeMemoryNow, null, delegate { TrimBot(); ScheduleSelfTrim(1); }));
        menu.Items.Add(new ToolStripSeparator());
        AddSetting(Strings.MinimizeToTray, settings.Minimize, delegate(bool v) { settings.Minimize = v; });
        AddSetting(Strings.CloseToTray, settings.Close, delegate(bool v) { settings.Close = v; }).ToolTipText = Strings.CloseToTrayTip;
        menu.ShowItemToolTips = true;
        AddSetting(Strings.CtrlWToTray, settings.CtrlW, delegate(bool v) { settings.CtrlW = v; });
        int trimMinutes = settings.TrimAfterMinutes > 0 ? settings.TrimAfterMinutes : 10;
        AddSetting(Strings.TrimAfter(trimMinutes), settings.TrimAfterMinutes > 0, delegate(bool v) { settings.TrimAfterMinutes = v ? trimMinutes : 0; ArmBotTrim(); });
        watchLoginItem = new ToolStripMenuItem(Strings.WatchAtLogin) { ToolTipText = Strings.WatchAtLoginTip };
        watchLoginItem.Click += delegate
        {
            if (updatingMenu) return;
            LoginMode next = ReadLoginMode() == LoginMode.Watch ? LoginMode.Off : LoginMode.Watch;
            WriteLoginMode(next);
            SyncLoginMenuItems();
        };
        menu.Items.Add(watchLoginItem);
        autoStartBotItem = new ToolStripMenuItem(Strings.AutoStart);
        autoStartBotItem.Click += delegate
        {
            if (updatingMenu) return;
            LoginMode next = ReadLoginMode() == LoginMode.Autostart ? LoginMode.Off : LoginMode.Autostart;
            WriteLoginMode(next);
            SyncLoginMenuItems();
        };
        menu.Items.Add(autoStartBotItem);
        SyncLoginMenuItems();
        menu.Items.Add(new ToolStripSeparator());
        quitBotItem = new ToolStripMenuItem(Strings.QuitBot, null, delegate { QuitBot(false); }) { ToolTipText = Strings.QuitBotTip };
        menu.Items.Add(quitBotItem);
        menu.Items.Add(new ToolStripMenuItem(Strings.ExitTray, null, delegate { RequestExitAll(); }));
    }
    private void SyncLoginMenuItems()
    {
        if (watchLoginItem == null || autoStartBotItem == null) return;
        LoginMode mode = ReadLoginMode();
        updatingMenu = true;
        try
        {
            watchLoginItem.Checked = (mode == LoginMode.Watch);
            autoStartBotItem.Checked = (mode == LoginMode.Autostart);
        }
        finally { updatingMenu = false; }
    }
    private static string MenuFontFamily()
    {
        bool yahei = false, segoe = false;
        using (System.Drawing.Text.InstalledFontCollection fonts = new System.Drawing.Text.InstalledFontCollection())
            foreach (FontFamily family in fonts.Families)
            {
                if (family.Name == "Microsoft YaHei UI") yahei = true;
                if (family.Name == "Segoe UI") segoe = true;
            }
        return yahei ? "Microsoft YaHei UI" : segoe ? "Segoe UI" : SystemFonts.MenuFont.FontFamily.Name;
    }
    private ToolStripMenuItem AddSetting(string text, bool value, Action<bool> set)
    {
        ToolStripMenuItem item = new ToolStripMenuItem(text) { Checked = value, CheckOnClick = true };
        item.CheckedChanged += delegate { set(item.Checked); settings.Save(); UpdateState(); };
        menu.Items.Add(item);
        return item;
    }
    private static string FormatLoginCommand(LoginMode mode)
    {
        string quotedExe = "\"" + Application.ExecutablePath + "\"";
        switch (mode)
        {
            case LoginMode.Watch: return quotedExe + " --watch";
            case LoginMode.Autostart: return quotedExe + " --autostart";
            default: throw new ArgumentOutOfRangeException("mode", mode, "Unsupported LoginMode command");
        }
    }
    private static LoginMode ReadLoginMode()
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunRegistryPath))
            {
                if (key == null) return LoginMode.Off;
                string raw = key.GetValue(RunValueName) as string;
                if (string.IsNullOrEmpty(raw)) return LoginMode.Off;
                string trimmed = raw.Trim();
                if (string.Equals(trimmed, FormatLoginCommand(LoginMode.Watch), StringComparison.OrdinalIgnoreCase)) return LoginMode.Watch;
                if (string.Equals(trimmed, FormatLoginCommand(LoginMode.Autostart), StringComparison.OrdinalIgnoreCase)) return LoginMode.Autostart;
                Log.Write("Mismatched or unrecognized Run registry command for GrokTray: " + raw);
                return LoginMode.Off;
            }
        }
        catch (Exception ex) { Log.Write("Read login mode: " + ex.Message); return LoginMode.Off; }
    }
    private static void WriteLoginMode(LoginMode mode)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunRegistryPath))
            {
                switch (mode)
                {
                    case LoginMode.Off:
                        key.DeleteValue(RunValueName, false);
                        break;
                    case LoginMode.Watch:
                    case LoginMode.Autostart:
                        key.SetValue(RunValueName, FormatLoginCommand(mode), RegistryValueKind.String);
                        break;
                    default:
                        throw new ArgumentOutOfRangeException("mode", mode, "Unsupported LoginMode");
                }
            }
            Log.Write("LoginMode=" + mode);
        }
        catch (Exception ex) { Log.Write("LoginMode error: " + ex); MessageBox.Show(ex.Message, "GrokTray"); }
    }
    private void Dispatch(Action action)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        try { dispatcher.BeginInvoke((MethodInvoker)delegate { if (Volatile.Read(ref stopped) == 0) action(); }); }
        catch (InvalidOperationException) { }
    }
    internal void DispatchShutdown() { Dispatch(delegate { Shutdown(true); ExitThread(); }); }
    private void DispatchLog(string text) { Dispatch(delegate { Log.Write(text); }); }
    private static void UnhookWinEventChecked(IntPtr hook)
    {
        if (!Native.UnhookWinEvent(hook)) Log.Write("UnhookWinEvent failed: hook=" + BotWindows.Hex(hook));
    }
    private void DispatchHide(WindowInfo w, string reason) { Dispatch(delegate { Hide(w, reason); }); }
    private void SyncDiscoveryHooks()
    {
        if (Volatile.Read(ref stopped) != 0 || current != null)
        {
            foreach (IntPtr hook in discoveryHooks) UnhookWinEventChecked(hook);
            discoveryHooks.Clear();
            monitor.Stop();
            return;
        }
        if (discoveryHooks.Count == 2) { monitor.Stop(); return; }
        foreach (IntPtr hook in discoveryHooks) UnhookWinEventChecked(hook);
        discoveryHooks.Clear();
        IntPtr showHook = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, eventCallback, 0, 0, 2);
        IntPtr nameHook = Native.SetWinEventHook(0x800C, 0x800C, IntPtr.Zero, eventCallback, 0, 0, 2);
        if (showHook != IntPtr.Zero && nameHook != IntPtr.Zero)
        {
            discoveryHooks.Add(showHook);
            discoveryHooks.Add(nameHook);
            monitor.Stop();
        }
        else
        {
            if (showHook != IntPtr.Zero) UnhookWinEventChecked(showHook);
            if (nameHook != IntPtr.Zero) UnhookWinEventChecked(nameHook);
            Log.Write("Discovery WinEvent hook failed (Win32=" + Marshal.GetLastWin32Error() + "); falling back to 3s monitor");
            monitor.Start();
        }
    }
    private void ClearExitingProcess()
    {
        if (exitingRegistration != null) { exitingRegistration.Unregister(null); exitingRegistration = null; }
        if (exitingProcess != null) { exitingProcess.Dispose(); exitingProcess = null; }
    }
    private void SettleBotExit()
    {
        ClearExitingProcess();
        bool exitAll = exitTrayAfterBot;
        exitTrayAfterBot = false;
        bypass = false;
        revealWait.Stop();
        exitWait.Stop();
        Log.Write("Grok Bot exited");
        RefreshWindow();
        if (current == null && exitAll)
        {
            Shutdown(false);
            ExitThread();
        }
    }
    private void RefreshWindow()
    {
        WindowInfo found = BotWindows.Find(current);
        if (found != current)
        {
            WindowInfo old = current;
            if (processRegistration != null) { processRegistration.Unregister(null); processRegistration = null; }
            foreach (IntPtr hook in processHooks) UnhookWinEventChecked(hook); processHooks.Clear();
            current = found;
            lock (hiddenGate) hidden.RemoveAll(delegate(WindowInfo w) { return w == old; });
            botTrim.Stop(); hiddenSince = DateTime.MinValue; trimmedHidden = false;
            bool settleNow = false;
            if (old != null)
            {
                if (found == null && (bypass || exitTrayAfterBot))
                {
                    ClearExitingProcess();
                    if (old.Alive())
                    {
                        exitingProcess = old;
                        WindowInfo tracked = old;
                        exitingRegistration = ThreadPool.RegisterWaitForSingleObject(tracked.ProcessWait, delegate
                        {
                            Dispatch(delegate { if (exitingProcess == tracked) SettleBotExit(); });
                        }, null, Timeout.Infinite, true);
                        old = null;
                    }
                    else
                    {
                        settleNow = true;
                    }
                }
                if (old != null) old.Dispose();
            }
            if (found != null)
            {
                ClearExitingProcess();
                if (dormant)
                {
                    dormant = false;
                    tray.Visible = true;
                    Log.Write("Attached to Grok Bot; tray shown");
                    ScheduleSelfTrim(5000);
                }
                processRegistration = ThreadPool.RegisterWaitForSingleObject(found.ProcessWait, delegate
                {
                    Dispatch(delegate
                    {
                        if (current == found) SettleBotExit();
                    });
                }, null, Timeout.Infinite, true);
                AddProcessHook(0x8001, 0x8003, found.Pid);
                AddProcessHook(0x16, 0x16, found.Pid);
            }
            Log.Write(found == null ? "Main window unavailable" : "Main window pid=" + found.Pid + " hwnd=" + BotWindows.Hex(found.Handle));
            if (settleNow)
            {
                SyncDiscoveryHooks();
                UpdateState();
                SettleBotExit();
                return;
            }
        }
        SyncDiscoveryHooks();
        UpdateState();
    }
    private void AddProcessHook(uint first, uint last, int pid)
    {
        IntPtr hook = Native.SetWinEventHook(first, last, IntPtr.Zero, eventCallback, (uint)pid, 0, 2);
        if (hook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error(), "Process WinEvent hook failed");
        processHooks.Add(hook);
    }
    private void UpdateState()
    {
        WindowInfo w = current;
        bool visible = w != null && Native.IsWindowVisible(w.Handle) && !Native.IsIconic(w.Handle);
        bool foreground = w != null && Native.GetAncestor(Native.GetForegroundWindow(), 2) == w.Handle;
        hooks.SetDesired(!bypass && visible && (settings.Close || settings.Minimize), !bypass && foreground && (settings.Close || settings.CtrlW));
        tray.Icon = w == null ? grayIcon : botIcon;
        tray.Text = w == null ? Strings.TipNotRunning : visible ? Strings.TipRunning : Strings.TipHidden;
        if (w != null && !Native.IsWindowVisible(w.Handle))
        { if (hiddenSince == DateTime.MinValue) { hiddenSince = DateTime.UtcNow; trimmedHidden = false; ArmBotTrim(); } }
        else { hiddenSince = DateTime.MinValue; trimmedHidden = false; botTrim.Stop(); }
    }
    private void UpdateMenu()
    {
        RefreshWindow();
        SyncLoginMenuItems();
        bool light = true;
        try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize")) light = key == null || Convert.ToInt32(key.GetValue("AppsUseLightTheme", 1)) != 0; } catch { }
        if (themeDirty || renderer.Light != light) { renderer.Light = light; themeDirty = false; }
        menu.BackColor = renderer.Background; menu.ForeColor = renderer.TextColor;
        float scale; using (Graphics g = menu.CreateGraphics()) scale = g.DpiX / 96f;
        renderer.Scale = scale;
        statusItem.Margin = new Padding(0, (int)Math.Round(6 * scale), 0, 0);
        foreach (ToolStripItem item in menu.Items) { item.AutoSize = false; item.Height = (int)Math.Round((item is ToolStripSeparator ? 9 : 30) * scale); item.Width = (int)Math.Round(340 * scale); }
        WindowInfo w = current; bool visible = w != null && Native.IsWindowVisible(w.Handle) && !Native.IsIconic(w.Handle);
        showItem.Text = visible ? Strings.HideToTray : Strings.ShowBot; quitBotItem.Enabled = w != null && !bypass;
        string version = "";
        try
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Grok Bot\desktop-status.json");
            Match match = Regex.Match(File.ReadAllText(path), "\"appVersion\"\\s*:\\s*\"([^\"]+)\"");
            if (match.Success) version = " " + match.Groups[1].Value;
        }
        catch { }
        statusItem.Text = "Grok Bot" + version + " · " + (w == null ? Strings.NotRunning : visible ? Strings.Running : Strings.Hidden) +
            (w == null ? "" : " · " + Strings.MemoryLabel + FormatMemory(BotMemory(false)));
    }
    private void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
    {
        if (Volatile.Read(ref stopped) != 0) return;
        WindowInfo w = current;
        if (w == null)
        {
            if ((evt == 0x8002 || evt == 0x800C) && (objectId != 0 || childId != 0)) return;
            if ((evt == 3 || evt == 0x8002 || evt == 0x800C) && BotWindows.IsBotWindow(hwnd))
                Dispatch(RefreshWindow);
            return;
        }
        if (evt == 3) { UpdateState(); return; }
        if (hwnd != w.Handle) return;
        if (evt == 0x16) { if (settings.Minimize && !bypass) DispatchHide(w, "EVENT_SYSTEM_MINIMIZESTART"); }
        else if (objectId == 0 && childId == 0)
        {
            if (evt == 0x8001) Dispatch(RefreshWindow);
            else { UpdateState(); ScheduleSelfTrim(5000); }
        }
    }
    private static bool IsFrontmostApp(WindowInfo w)
    {
        if (w == null || !Native.IsWindowVisible(w.Handle) || Native.IsIconic(w.Handle))
        { Log.Write("DEBUG tray toggle path=not-visible firstClass=<none> frontmost=False"); return false; }
        Native.RECT botRect;
        if (!Native.GetWindowRect(w.Handle, out botRect)) return false;
        botRect = BotWindows.VisibleRect(w.Handle, botRect);
        long botArea = Math.Max(0L, (long)botRect.Right - botRect.Left) * Math.Max(0L, (long)botRect.Bottom - botRect.Top);
        if (botArea == 0) return false;
        uint ownPid = Native.GetCurrentProcessId();
        for (IntPtr hwnd = Native.GetTopWindow(IntPtr.Zero); hwnd != IntPtr.Zero; hwnd = Native.GetWindow(hwnd, 2)) // GW_HWNDNEXT
        {
            if (!Native.IsWindowVisible(hwnd)) continue;
            int cloaked;
            if (Native.DwmGetWindowAttribute(hwnd, 14, out cloaked, 4) == 0 && cloaked != 0) continue;
            int style = Native.GetWindowLong(hwnd, -20); // GWL_EXSTYLE
            if ((style & (0x80 | 0x08000000)) != 0) continue; // TOOLWINDOW, NOACTIVATE
            if ((style & (0x80000 | 0x20)) == (0x80000 | 0x20)) continue; // LAYERED + TRANSPARENT: click-through overlay
            Native.RECT rect;
            if (!Native.GetWindowRect(hwnd, out rect) || rect.Right <= rect.Left || rect.Bottom <= rect.Top) continue;
            uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
            if (pid == ownPid) continue;
            string className = BotWindows.Class(hwnd);
            switch (className)
            {
                case "Shell_TrayWnd": case "Shell_SecondaryTrayWnd": case "NotifyIconOverflowWindow":
                case "TopLevelWindowForOverflowXamlIsland": case "Windows.UI.Core.CoreWindow":
                case "XamlExplorerHostIslandWindow": case "Progman": case "WorkerW": continue;
            }
            bool frontmost = hwnd == w.Handle || Native.GetAncestor(hwnd, 2) == w.Handle || Native.GetAncestor(hwnd, 3) == w.Handle; // GA_ROOT / GA_ROOTOWNER
            if (!frontmost && (style & 0x8) != 0) // TOPMOST only obscures Grok when it covers at least half its visible rectangle.
            {
                rect = BotWindows.VisibleRect(hwnd, rect);
                long overlap = Math.Max(0L, (long)Math.Min(rect.Right, botRect.Right) - Math.Max(rect.Left, botRect.Left)) *
                    Math.Max(0L, (long)Math.Min(rect.Bottom, botRect.Bottom) - Math.Max(rect.Top, botRect.Top));
                if (overlap < botArea / 2.0) continue;
            }
            Log.Write("DEBUG tray toggle path=z-order firstClass=" + className + " frontmost=" + frontmost);
            return frontmost;
        }
        Log.Write("DEBUG tray toggle path=z-order firstClass=<none> frontmost=False");
        return false;
    }
    private void Toggle()
    {
        CancelSilent(); RefreshWindow(); WindowInfo w = current;
        if (IsFrontmostApp(w)) Hide(w, "tray toggle"); else ShowKnown(w);
    }
    private void CancelSilent() { pendingSilent = false; startup.Stop(); }
    private void ShowBot()
    {
        CancelSilent();
        if (dormant)
        {
            dormant = false;
            tray.Visible = true;
            Log.Write("Woken from dormant watch; tray shown");
        }
        RefreshWindow();
        ShowKnown(current);
    }
    private void ShowKnown(WindowInfo w)
    {
        if (w == null) { StartBot(); return; }
        Show(w); Native.SetForegroundWindow(w.Handle);
        Dispatch(delegate { if (current == w && Native.IsWindowVisible(w.Handle) && !Native.IsIconic(w.Handle)) Native.SetForegroundWindow(w.Handle); });
        Log.Write("Show hwnd=" + BotWindows.Hex(w.Handle));
    }
    private bool StartBot()
    {
        if (BotLocator.ImagePath == null) { Log.Write("Launch skipped: Grok Bot path unknown"); MessageBox.Show(Strings.BotPathMissing, "GrokTray"); return false; }
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(BotLocator.ImagePath) { UseShellExecute = true };
            if (!string.IsNullOrEmpty(settings.BotArgs)) psi.Arguments = settings.BotArgs;
            using (Process p = Process.Start(psi)) { }
            Log.Write(string.IsNullOrEmpty(settings.BotArgs) ? "Launched Grok Bot" : "Launched Grok Bot with custom botArgs");
            return true;
        }
        catch (Exception ex) { Log.Write("Launch error: " + ex); MessageBox.Show(Strings.LaunchFailed(ex.Message), "GrokTray"); return false; }
    }
    private void Show(WindowInfo w)
    {
        Native.ShowWindowAsync(w.Handle, Native.IsIconic(w.Handle) ? 9 : 5);
        lock (hiddenGate) hidden.RemoveAll(delegate(WindowInfo h) { return h == w; });
        hiddenSince = DateTime.MinValue; botTrim.Stop(); ScheduleSelfTrim(5000);
    }
    private void Hide(WindowInfo w, string reason)
    {
        lock (hiddenGate)
        {
            if (bypass || Volatile.Read(ref stopped) != 0 || !BotWindows.Valid(w)) return;
            if (!hidden.Contains(w)) hidden.Add(w);
            Native.ShowWindowAsync(w.Handle, 0);
        }
        ScheduleSelfTrim(5000);
        Log.Write("Hide pid=" + w.Pid + " hwnd=" + BotWindows.Hex(w.Handle) + "; " + reason);
    }
    private void RequestExitAll()
    {
        CancelSilent();
        RefreshWindow();
        if (current == null)
        {
            Shutdown(false);
            ExitThread();
            return;
        }
        QuitBot(true);
    }
    private void QuitBot(bool exitAll)
    {
        CancelSilent();
        RefreshWindow();
        WindowInfo w = current;
        if (w == null)
        {
            if (exitAll) { Shutdown(false); ExitThread(); }
            return;
        }
        if (exitAll) exitTrayAfterBot = true;
        if (bypass) return;
        bypass = true;
        UpdateState();
        revealWait.Start();
        exitWait.Start();
        if (!Native.PostMessage(w.Handle, 0x10, IntPtr.Zero, IntPtr.Zero))
        {
            int err = Marshal.GetLastWin32Error();
            revealWait.Stop();
            exitWait.Stop();
            bypass = false;
            bool failedExitAll = exitTrayAfterBot;
            exitTrayAfterBot = false;
            UpdateState();
            Log.Write("WM_CLOSE failed: " + err);
            RefreshWindow();
            if (current == null && failedExitAll) { Shutdown(false); ExitThread(); }
        }
        else
        {
            Log.Write("Requested real exit pid=" + w.Pid + " (exitAll=" + exitTrayAfterBot + "); waiting up to 15s");
        }
    }
    private void RevealBlockingQuitWindow()
    {
        WindowInfo w = current;
        if (!bypass || w == null || !BotWindows.Valid(w)) return;
        if (!Native.IsWindowVisible(w.Handle) || Native.IsIconic(w.Handle))
        {
            Log.Write("Grok Bot still alive 3s after WM_CLOSE; showing window and retrying WM_CLOSE");
            Show(w);
            Native.SetForegroundWindow(w.Handle);
            Native.PostMessage(w.Handle, 0x10, IntPtr.Zero, IntPtr.Zero);
        }
    }
    private void ArmBotTrim()
    {
        botTrim.Stop();
        if (settings.TrimAfterMinutes == 0 || hiddenSince == DateTime.MinValue || trimmedHidden) return;
        double remaining = settings.TrimAfterMinutes * 60000.0 - (DateTime.UtcNow - hiddenSince).TotalMilliseconds;
        botTrim.Interval = (int)Math.Max(1, Math.Min(int.MaxValue, remaining)); botTrim.Start();
    }
    private static string FormatMemory(ulong bytes) { return bytes >= 1073741824 ? (bytes / 1073741824.0).ToString("F1") + " GB" : (bytes / 1048576.0).ToString("F0") + " MB"; }
    private static ulong BotMemory(bool trim)
    {
        ulong before = 0, after = 0;
        // Process enumeration is restricted to explicit memory statistics/reclamation.
        Process[] processes = Process.GetProcessesByName("Grok Bot");
        foreach (Process process in processes)
        {
            using (process)
            {
                IntPtr handle = IntPtr.Zero;
                try
                {
                    handle = Native.OpenProcess(trim ? 0x1100u : 0x1000u, false, (uint)process.Id);
                    if (handle == IntPtr.Zero) { if (trim) Log.Write("Trim OpenProcess failed pid=" + process.Id + ": " + Marshal.GetLastWin32Error()); continue; }
                    Native.PROCESS_MEMORY_COUNTERS counters = new Native.PROCESS_MEMORY_COUNTERS(); counters.Size = (uint)Marshal.SizeOf(typeof(Native.PROCESS_MEMORY_COUNTERS));
                    if (Native.K32GetProcessMemoryInfo(handle, ref counters, counters.Size)) before += counters.WorkingSetSize.ToUInt64();
                    if (trim && !Native.K32EmptyWorkingSet(handle)) Log.Write("EmptyWorkingSet failed pid=" + process.Id + ": " + Marshal.GetLastWin32Error());
                    if (Native.K32GetProcessMemoryInfo(handle, ref counters, counters.Size)) after += counters.WorkingSetSize.ToUInt64();
                }
                catch (Exception ex) { Log.Write("Bot memory: " + ex.Message); }
                finally { if (handle != IntPtr.Zero) Native.CloseHandle(handle); }
            }
        }
        if (trim) Log.Write("Grok Bot working set: " + FormatMemory(before) + " -> " + FormatMemory(after));
        return before;
    }
    private void TrimBot() { try { BotMemory(true); } catch (Exception ex) { Log.Write("Trim: " + ex.Message); } }
    private void ScheduleSelfTrim(int delay) { selfTrim.Stop(); selfTrim.Interval = delay; selfTrim.Start(); }
    private static void TrimSelf() { GC.Collect(); GC.WaitForPendingFinalizers(); Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1)); }
    private void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e) { Dispatch(delegate { themeDirty = true; }); }
    private void OnSessionEnding(object sender, SessionEndingEventArgs e) { RestoreHidden(); }
    private void OnSessionEnded(object sender, SessionEndedEventArgs e) { Shutdown(true); }
    private void OnApplicationExit(object sender, EventArgs e) { Shutdown(false); }
    private void RestoreHidden()
    {
        lock (hiddenGate)
        {
            // Queue a restore even if an earlier asynchronous hide has not reached the target thread yet.
            foreach (WindowInfo w in hidden)
                if (BotWindows.Valid(w))
                { Native.ShowWindowAsync(w.Handle, Native.IsIconic(w.Handle) ? 9 : 5); Log.Write("Safety restore hwnd=" + BotWindows.Hex(w.Handle)); }
            hidden.Clear();
        }
    }
    internal void EmergencyRestore()
    {
        lock (hiddenGate) { bypass = true; RestoreHidden(); }
    }
    internal void Shutdown(bool restoreHidden)
    {
        if (dispatcher.InvokeRequired) { if (restoreHidden) EmergencyRestore(); DispatchShutdown(); return; }
        lock (hiddenGate)
        {
            if (Volatile.Read(ref stopped) != 0) return;
            Volatile.Write(ref stopped, 1);
            bypass = true;
            if (restoreHidden) RestoreHidden();
            else hidden.Clear();
        }
        monitor.Stop(); startup.Stop(); selfTrim.Stop(); botTrim.Stop(); revealWait.Stop(); exitWait.Stop();
        if (foregroundHook != IntPtr.Zero) { UnhookWinEventChecked(foregroundHook); foregroundHook = IntPtr.Zero; }
        foreach (IntPtr hook in discoveryHooks) UnhookWinEventChecked(hook); discoveryHooks.Clear();
        foreach (IntPtr hook in processHooks) UnhookWinEventChecked(hook); processHooks.Clear();
        if (hooks != null) hooks.Stop();
        if (processRegistration != null) { processRegistration.Unregister(null); processRegistration = null; }
        ClearExitingProcess();
        if (exitRegistration != null) exitRegistration.Unregister(null);
        if (exitTrayOnlyRegistration != null) exitTrayOnlyRegistration.Unregister(null);
        if (current != null) { current.Dispose(); current = null; }
        Log.Write("Stopped; hooks removed");
    }
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            Shutdown(false);
            SystemEvents.SessionEnding -= OnSessionEnding; SystemEvents.SessionEnded -= OnSessionEnded;
            SystemEvents.UserPreferenceChanged -= OnPreferenceChanged; Application.ApplicationExit -= OnApplicationExit;
            monitor.Dispose(); startup.Dispose(); selfTrim.Dispose(); botTrim.Dispose(); revealWait.Dispose(); exitWait.Dispose();
            if (wakeRegistration != null) wakeRegistration.Unregister(null); if (wake != null) wake.Dispose();
            if (exitRequest != null) exitRequest.Dispose();
            if (exitTrayOnlyRequest != null) exitTrayOnlyRequest.Dispose();
            tray.Visible = false; tray.Dispose(); menu.Dispose(); dispatcher.Dispose();
            if (renderer != null) renderer.Dispose();
            if (normalFont != null) normalFont.Dispose(); if (boldFont != null) boldFont.Dispose(); if (statusFont != null) statusFont.Dispose();
            if (botIcon != null) botIcon.Dispose(); if (grayIcon != null) grayIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed class MenuRenderer : ToolStripRenderer, IDisposable
{
    internal bool Light = true;
    internal float Scale = 1;
    internal Color Background { get { return Light ? Color.FromArgb(249,249,249) : Color.FromArgb(44,44,44); } }
    internal Color TextColor { get { return Light ? Color.FromArgb(26,26,26) : Color.White; } }
    private readonly Font checkFont;
    private readonly string check;
    internal MenuRenderer()
    {
        using (System.Drawing.Text.InstalledFontCollection fonts = new System.Drawing.Text.InstalledFontCollection())
        {
            string family = null;
            foreach (FontFamily f in fonts.Families) if (f.Name == "Segoe Fluent Icons") { family = f.Name; break; }
            if (family == null) foreach (FontFamily f in fonts.Families) if (f.Name == "Segoe MDL2 Assets") { family = f.Name; break; }
            check = family == null ? "✓" : "\uE73E"; checkFont = new Font(family ?? "Segoe UI", 10);
        }
    }
    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Background); }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) { }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        if (!e.Item.Selected || !e.Item.Enabled) return;
        Rectangle r = new Rectangle((int)(4*Scale), (int)(2*Scale), e.Item.Width-(int)(8*Scale), e.Item.Height-(int)(4*Scale));
        float d = 8*Scale;
        using (GraphicsPath path = new GraphicsPath()) using (Brush brush = new SolidBrush(Light ? Color.FromArgb(234,234,234) : Color.FromArgb(58,58,58)))
        {
            path.AddArc(r.Left,r.Top,d,d,180,90); path.AddArc(r.Right-d,r.Top,d,d,270,90);
            path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); path.AddArc(r.Left,r.Bottom-d,d,d,90,90); path.CloseFigure();
            SmoothingMode old = e.Graphics.SmoothingMode; e.Graphics.SmoothingMode = SmoothingMode.AntiAlias; e.Graphics.FillPath(brush,path); e.Graphics.SmoothingMode = old;
        }
    }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        e.TextColor = e.Item.Enabled ? TextColor : Light ? Color.FromArgb(107,107,107) : Color.FromArgb(154,154,154);
        int left = (int)Math.Round(36 * Scale);
        e.TextRectangle = new Rectangle(left, 0, Math.Max(0, e.Item.Width - left - (int)Math.Round(12 * Scale)), e.Item.Height);
        e.TextFormat = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
        TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, e.TextColor, e.TextFormat);
    }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
    {
        TextFormatFlags flags = TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine;
        Size glyph = TextRenderer.MeasureText(e.Graphics, check, checkFont, new Size(int.MaxValue, int.MaxValue), flags);
        int columnLeft = (int)Math.Round(4 * Scale), columnWidth = (int)Math.Round(28 * Scale);
        Point origin = new Point(columnLeft + (columnWidth - glyph.Width) / 2, (e.Item.Height - glyph.Height) / 2);
        TextRenderer.DrawText(e.Graphics, check, checkFont, origin, TextColor, flags);
    }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    { using (Pen pen = new Pen(Light ? Color.FromArgb(222,222,222) : Color.FromArgb(65,65,65))) e.Graphics.DrawLine(pen, 12*Scale, e.Item.Height/2, e.Item.Width-12*Scale, e.Item.Height/2); }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    { using (Pen pen = new Pen(Light ? Color.FromArgb(215,215,215) : Color.FromArgb(65,65,65))) e.Graphics.DrawRectangle(pen,0,0,e.ToolStrip.Width-1,e.ToolStrip.Height-1); }
    public void Dispose() { checkFont.Dispose(); }
}

internal sealed class HookThread
{
    private readonly Settings settings;
    private readonly Func<WindowInfo> window;
    private readonly Func<bool> bypass;
    private readonly Action<WindowInfo, string> hide;
    private readonly Action<string> log;
    private readonly Action failed;
    private readonly Native.HookProc mouseProc;
    private readonly Native.HookProc keyProc;
    private readonly Thread thread;
    private readonly ManualResetEvent ready = new ManualResetEvent(false);
    private IntPtr mouseHook, keyHook;
    private uint threadId;
    private Exception startError;
    private WindowInfo mouseDown;
    private string downMethod;
    private int downHit;
    private volatile bool wantMouse, wantKey;
    private const uint ReconcileMessage = 0x8001;
    private readonly HashSet<int> swallowedKeys = new HashSet<int>();
    private volatile bool stopping;

    internal HookThread(Settings settings, Func<WindowInfo> window, Func<bool> bypass, Action<WindowInfo, string> hide, Action<string> log, Action failed)
    {
        this.settings = settings; this.window = window; this.bypass = bypass; this.hide = hide; this.log = log; this.failed = failed;
        mouseProc = Mouse; keyProc = Keyboard;
        thread = new Thread(Run); thread.IsBackground = true; thread.Name = "GrokTray input hooks";
    }
    internal void Start()
    {
        thread.Start();
        if (!ready.WaitOne(5000)) { Stop(); throw new TimeoutException("Hook thread startup timed out"); }
        if (startError != null) throw new InvalidOperationException("Input hook installation failed", startError);
    }
    private void Run()
    {
        try
        {
            threadId = Native.GetCurrentThreadId();
            Native.MSG message;
            Native.PeekMessage(out message, IntPtr.Zero, 0, 0, 0);
            Reconcile();
            ready.Set();
            while (!stopping)
            {
                int result = Native.GetMessage(out message, IntPtr.Zero, 0, 0);
                if (result == 0) break;
                if (result == -1) throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                if (message.Message == ReconcileMessage) Reconcile();
                else { Native.TranslateMessage(ref message); Native.DispatchMessage(ref message); }
            }
        }
        catch (Exception ex) { startError = ex; log("Hook thread error: " + ex); ready.Set(); failed(); }
        finally { RemoveHooks(); }
    }
    private void RemoveHooks()
    {
        IntPtr mouse = Interlocked.Exchange(ref mouseHook, IntPtr.Zero);
        IntPtr key = Interlocked.Exchange(ref keyHook, IntPtr.Zero);
        if (mouse != IntPtr.Zero) Native.UnhookWindowsHookEx(mouse);
        if (key != IntPtr.Zero) Native.UnhookWindowsHookEx(key);
    }
    internal void Stop()
    {
        stopping = true;
        RemoveHooks();
        if (threadId != 0) Native.PostThreadMessage(threadId, 0x0012, IntPtr.Zero, IntPtr.Zero);
        if (thread.IsAlive && Thread.CurrentThread != thread) thread.Join(1000);
    }
    internal void SetDesired(bool mouse, bool key)
    {
        if (wantMouse == mouse && wantKey == key) return;
        wantMouse = mouse; wantKey = key;
        if (threadId != 0) Native.PostThreadMessage(threadId, ReconcileMessage, IntPtr.Zero, IntPtr.Zero);
    }
    private void Reconcile()
    {
        if (stopping) return;
        bool mouse = wantMouse || mouseDown != null;
        bool key = wantKey || swallowedKeys.Count != 0;
        if (mouse && mouseHook == IntPtr.Zero)
        {
            mouseHook = Native.SetWindowsHookEx(14, mouseProc, Native.GetModuleHandle(null), 0);
            if (mouseHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            log("DEBUG mouse hook installed");
        }
        else if (!mouse && mouseHook != IntPtr.Zero)
        { Native.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; log("DEBUG mouse hook removed"); }
        if (key && keyHook == IntPtr.Zero)
        {
            keyHook = Native.SetWindowsHookEx(13, keyProc, Native.GetModuleHandle(null), 0);
            if (keyHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            log("DEBUG keyboard hook installed");
        }
        else if (!key && keyHook != IntPtr.Zero)
        { Native.UnhookWindowsHookEx(keyHook); keyHook = IntPtr.Zero; log("DEBUG keyboard hook removed"); }
    }
    private int DetectButton(WindowInfo w, Native.POINT point, out string method)
    {
        method = "";
        if (Native.GetAncestor(Native.WindowFromPoint(point), 2) != w.Handle) return 0;
        IntPtr hit;
        if (Native.HitTest(w.Handle, point, out hit))
        {
            if (settings.Minimize && hit.ToInt64() == 8) { method = "hittest HTMINBUTTON"; return 8; }
            if (settings.Close && settings.CloseDetect != CloseDetectMode.Geometry && hit.ToInt64() == 20) { method = "hittest HTCLOSE"; return 20; }
        }
        if (!settings.Close || settings.CloseDetect == CloseDetectMode.HitTest) return 0;
        Native.RECT r;
        if (!Native.GetWindowRect(w.Handle, out r)) return 0;
        r = BotWindows.VisibleRect(w.Handle, r);
        double scale = Native.Dpi(w.Handle) / 96.0;
        bool close = point.X >= r.Right - 46 * scale && point.X < r.Right && point.Y >= r.Top && point.Y < r.Top + 51 * scale;
        if (close) method = "geometry (closeDetect=" + Settings.FormatCloseDetect(settings.CloseDetect) + ")";
        return close ? 20 : 0;
    }
    private IntPtr Mouse(int code, IntPtr wp, IntPtr lp)
    {
        int message = wp.ToInt32();
        if (code < 0 || (message != 0x0201 && message != 0x0202)) return Native.CallNextHookEx(IntPtr.Zero, code, wp, lp);
        Native.POINT point = new Native.POINT(Marshal.ReadInt32(lp, 0), Marshal.ReadInt32(lp, 4));
        if (message == 0x0202 && mouseDown != null)
        {
            WindowInfo pressed = mouseDown; mouseDown = null;
            string method;
            if (!bypass() && window() == pressed && DetectButton(pressed, point, out method) == downHit)
                hide(pressed, "mouse button up: " + method + "; down: " + downMethod);
            else log("Swallowed mouse up; released outside button or interception disabled");
            Native.PostThreadMessage(threadId, ReconcileMessage, IntPtr.Zero, IntPtr.Zero);
            return new IntPtr(1);
        }
        if (message == 0x0201 && (settings.Close || settings.Minimize) && !bypass())
        {
            WindowInfo w = window(); string method;
            if (w != null)
            {
                int hit = DetectButton(w, point, out method);
                if (hit != 0) { mouseDown = w; downMethod = method; downHit = hit; log("Intercept mouse down: " + method); return new IntPtr(1); }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wp, lp);
    }
    private static bool Down(int key) { return (Native.GetAsyncKeyState(key) & 0x8000) != 0; }
    private IntPtr Keyboard(int code, IntPtr wp, IntPtr lp)
    {
        if (code >= 0)
        {
            int message = wp.ToInt32();
            if (message != 0x0100 && message != 0x0101 && message != 0x0104 && message != 0x0105) return Native.CallNextHookEx(IntPtr.Zero, code, wp, lp);
            int key = Marshal.ReadInt32(lp, 0);
            int flags = Marshal.ReadInt32(lp, 8);
            bool up = message == 0x0101 || message == 0x0105;
            bool down = message == 0x0100 || message == 0x0104;
            if (swallowedKeys.Contains(key))
            {
                if (up) { swallowedKeys.Remove(key); Native.PostThreadMessage(threadId, ReconcileMessage, IntPtr.Zero, IntPtr.Zero); }
                return new IntPtr(1);
            }
            WindowInfo w = window();
            if (down && !bypass() && w != null && Native.GetAncestor(Native.GetForegroundWindow(), 2) == w.Handle)
            {
                bool alt = (flags & 0x20) != 0 || Down(0x12);
                bool altF4 = settings.Close && key == 0x73 && alt;
                bool ctrlW = settings.CtrlW && key == 0x57 && Down(0x11) && !alt && !Down(0x10) && !Down(0x5B) && !Down(0x5C);
                if (altF4 || ctrlW)
                {
                    swallowedKeys.Add(key);
                    hide(w, altF4 ? "keyboard Alt+F4" : "keyboard Ctrl+W");
                    return new IntPtr(1);
                }
            }
        }
        return Native.CallNextHookEx(IntPtr.Zero, code, wp, lp);
    }
}

internal static class Native
{
    [StructLayout(LayoutKind.Sequential)] internal struct POINT { internal int X, Y; internal POINT(int x, int y) { X = x; Y = y; } }
    [StructLayout(LayoutKind.Sequential)] internal struct RECT { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] internal struct MONITORINFO { internal int Size; internal RECT Monitor, Work; internal uint Flags; }
    [StructLayout(LayoutKind.Sequential)] internal struct MSG { internal IntPtr Hwnd; internal uint Message; internal UIntPtr WParam; internal IntPtr LParam; internal uint Time; internal POINT Point; internal uint Private; }
    internal delegate bool EnumProc(IntPtr hwnd, IntPtr lp);
    internal delegate IntPtr HookProc(int code, IntPtr wp, IntPtr lp);
    internal delegate void WinEventProc(IntPtr hook, uint evt, IntPtr hwnd, int objectId, int childId, uint thread, uint time);
    internal static void EnableDpi()
    {
        try { if (SetProcessDpiAwarenessContext(new IntPtr(-4))) return; }
        catch (EntryPointNotFoundException) { }
        SetProcessDPIAware();
    }
    internal static uint Dpi(IntPtr hwnd)
    {
        try { uint dpi = GetDpiForWindow(hwnd); return dpi == 0 ? 96 : dpi; }
        catch (EntryPointNotFoundException) { return 96; }
    }
    internal static bool HitTest(IntPtr hwnd, POINT p, out IntPtr hit)
    {
        // WM_NCHITTEST packs signed screen coordinates into two 16-bit words, also on x64.
        int packed = unchecked((p.X & 0xffff) | ((p.Y & 0xffff) << 16));
        return SendMessageTimeout(hwnd, 0x0084, IntPtr.Zero, new IntPtr(packed), 2, 50, out hit) != IntPtr.Zero;
    }
    [StructLayout(LayoutKind.Sequential)] internal struct PROCESS_MEMORY_COUNTERS
    { internal uint Size, PageFaultCount; internal UIntPtr PeakWorkingSetSize, WorkingSetSize, QuotaPeakPagedPoolUsage, QuotaPagedPoolUsage, QuotaPeakNonPagedPoolUsage, QuotaNonPagedPoolUsage, PagefileUsage, PeakPagefileUsage; }
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, EntryPoint = "QueryFullProcessImageNameW", SetLastError = true)] internal static extern bool QueryFullProcessImageName(IntPtr process, uint flags, StringBuilder path, ref int length);
    [DllImport("kernel32.dll")] internal static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll")] internal static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);
    [DllImport("kernel32.dll")] internal static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] internal static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool K32EmptyWorkingSet(IntPtr process);
    [DllImport("kernel32.dll", SetLastError = true)] internal static extern bool K32GetProcessMemoryInfo(IntPtr process, ref PROCESS_MEMORY_COUNTERS counters, uint size);
    [DllImport("user32.dll")] internal static extern bool DestroyIcon(IntPtr icon);
    [DllImport("dwmapi.dll")] internal static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);
    [DllImport("dwmapi.dll")] internal static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("user32.dll")] private static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] private static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool EnumWindows(EnumProc callback, IntPtr lp);
    [DllImport("user32.dll")] internal static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] internal static extern IntPtr GetTopWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] internal static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] internal static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern int GetClassName(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] internal static extern bool ShowWindowAsync(IntPtr hwnd, int command);
    [DllImport("user32.dll")] internal static extern bool AllowSetForegroundWindow(int processId);
    [DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool PostMessage(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SendMessageTimeout(IntPtr hwnd, uint message, IntPtr wp, IntPtr lp, uint flags, uint timeout, out IntPtr result);
    [DllImport("user32.dll")] internal static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] internal static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] internal static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] internal static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc callback, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] internal static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll", SetLastError = true)] internal static extern IntPtr SetWindowsHookEx(int id, HookProc callback, IntPtr module, uint thread);
    [DllImport("user32.dll")] internal static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] internal static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] internal static extern short GetAsyncKeyState(int key);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] internal static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    [DllImport("kernel32.dll")] internal static extern uint GetCurrentProcessId();
    [DllImport("user32.dll", SetLastError = true)] internal static extern bool PostThreadMessage(uint thread, uint message, IntPtr wp, IntPtr lp);
    [DllImport("user32.dll")] internal static extern bool PeekMessage(out MSG message, IntPtr hwnd, uint min, uint max, uint flags);
    [DllImport("user32.dll", SetLastError = true)] internal static extern int GetMessage(out MSG message, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] internal static extern bool TranslateMessage(ref MSG message);
    [DllImport("user32.dll")] internal static extern IntPtr DispatchMessage(ref MSG message);
}
