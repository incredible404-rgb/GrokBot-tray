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
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("GrokTray")]
[assembly: AssemblyDescription("GrokTray - tray companion for Grok Bot")]
[assembly: AssemblyProduct("GrokTray")]
[assembly: AssemblyCopyright("MIT License")]
[assembly: AssemblyVersion("2.1.0.0")]
[assembly: AssemblyFileVersion("2.1.0.0")]
[assembly: AssemblyInformationalVersion("2.1.0")]

internal enum CommandKind { Run, ExitAll, ExitTrayOnly, Probe }
internal enum StartupMode { LaunchVisible, LaunchHidden, Watch }
internal enum CloseDetectMode { Auto, HitTest, Geometry }
internal enum UiLanguage { Auto, Zh, En }
internal enum LoginMode { Off, Watch, Autostart, OtherCopy }
internal enum CaptionButton { None, Minimize, Close }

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
        BotLocator.OverridePath = Config.BotPathOverride;
        BotLocator.Resolve();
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

        text.AppendLine("Bot version: " + BotLocator.Version);
        text.AppendLine("Bot windows:");
        foreach (string line in BotWindows.Describe()) text.AppendLine("  " + line);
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
                if (File.Exists(path) && new FileInfo(path).Length > 1024 * 1024)
                { File.Delete(path + ".old"); File.Move(path, path + ".old"); }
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
    private readonly List<string> preserved = new List<string>(); // Comments and keys written by a newer version.
    internal Settings()
    {
        if (!File.Exists(path)) return;
        try
        {
            foreach (string line in File.ReadAllLines(path))
            {
                string trimmed = line.Trim();
                if (trimmed.StartsWith("#") || trimmed.StartsWith(";")) { preserved.Add(line); continue; }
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
                        preserved.Add(line);
                        Log.Write("Unknown setting key in settings.ini kept as is: " + key);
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
            List<string> lines = new List<string> {
                "minimizeToTray=" + Minimize.ToString().ToLowerInvariant(),
                "closeToTray=" + Close.ToString().ToLowerInvariant(),
                "ctrlWToTray=" + CtrlW.ToString().ToLowerInvariant(),
                "closeDetect=" + FormatCloseDetect(CloseDetect),
                "trimAfterMinutes=" + TrimAfterMinutes,
                "language=" + FormatLanguage(Language),
                "botPath=" + BotPathOverride,
                "botArgs=" + BotArgs };
            lines.AddRange(preserved);
            string content = string.Join(Environment.NewLine, lines.ToArray()) + Environment.NewLine;
            if (File.Exists(path) && File.ReadAllText(path) == content) return;
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, content, Encoding.UTF8);
            if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
        }
        catch (Exception ex) { Log.Write("Save settings: " + ex.Message); }
    }
}

// Where Grok Bot is installed. Its updater may move or briefly remove the exe, so every launch and every
// unfamiliar window resolves again; the last known path survives while nothing better is found.
internal static class BotLocator
{
    internal static volatile string ImagePath;
    internal static string Source = "not found";
    internal static string OverridePath = "";
    private const string ExecutableName = "Grok Bot.exe";
    private const string CommandKey = @"Software\Classes\grokbot\shell\open\command";
    private static string versionKey, version = "";

    internal static void Resolve()
    {
        string source, path = Locate(out source);
        if (path == null && ImagePath == null)
        {
            // Registered but absent: most likely mid-update. Launching will wait for it.
            path = FromRegistry(Registry.CurrentUser, false) ?? FromRegistry(Registry.LocalMachine, false);
            source = "grokbot shell, file missing";
        }
        if (path == null || SamePath(path, ImagePath)) return;
        if (ImagePath != null) Log.Write("Bot path changed: " + ImagePath + " -> " + path + "; source=" + source);
        ImagePath = path; Source = source;
    }
    private static string Locate(out string source)
    {
        source = "settings botPath";
        if (!string.IsNullOrEmpty(OverridePath) && File.Exists(OverridePath)) return OverridePath;
        string path = FromRegistry(Registry.CurrentUser, true);
        source = "HKCU grokbot shell";
        if (path != null) return path;
        path = FromRegistry(Registry.LocalMachine, true);
        source = "HKLM grokbot shell";
        if (path != null) return path;
        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Programs\Grok Bot\" + ExecutableName);
        source = "LocalAppData Programs";
        if (File.Exists(path)) return path;
        path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), @"Grok Bot\" + ExecutableName);
        source = "%ProgramFiles%";
        return File.Exists(path) ? path : null;
    }
    private static string FromRegistry(RegistryKey root, bool mustExist)
    {
        try
        {
            using (RegistryKey key = root.OpenSubKey(CommandKey))
            {
                string command = key == null ? null : key.GetValue(null) as string;
                if (command == null) return null;
                Match match = Regex.Match(command, "^\\s*(?:\"([^\"]+)\"|(.+?\\.exe)(?=\\s|$))", RegexOptions.IgnoreCase);
                string path = match.Groups[1].Success ? match.Groups[1].Value : match.Groups[2].Value;
                return path.Length > 0 && (!mustExist || File.Exists(path)) ? path : null;
            }
        }
        catch (Exception ex) { Log.Write("Read grokbot shell command: " + ex.Message); return null; }
    }
    private static bool SamePath(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    internal static bool Matches(string imagePath)
    {
        if (SamePath(imagePath, ImagePath)) return true;
        string name = Path.GetFileName(imagePath);
        if (!SamePath(name, ExecutableName) && (ImagePath == null || !SamePath(name, Path.GetFileName(ImagePath)))) return false;
        Resolve();
        if (SamePath(imagePath, ImagePath)) return true;
        if (ImagePath != null && File.Exists(ImagePath)) return false; // A second copy; keep following the installed one.
        Log.Write("Bot path adopted from the running app: " + imagePath);
        ImagePath = imagePath; Source = "running app";
        return true;
    }
    // Changes whenever an update replaces the exe; empty while it is missing.
    internal static string Stamp()
    {
        string path = ImagePath;
        try { return path != null && File.Exists(path) ? path + "|" + File.GetLastWriteTimeUtc(path).Ticks : ""; }
        catch (IOException) { return ""; }
    }
    internal static string Version
    {
        get
        {
            string stamp = Stamp();
            if (stamp != versionKey)
            {
                versionKey = stamp; version = "";
                try { if (stamp.Length > 0) version = FileVersionInfo.GetVersionInfo(ImagePath).FileVersion ?? ""; }
                catch (IOException ex) { Log.Write("Bot version: " + ex.Message); }
            }
            return version;
        }
    }
}

// One string table for all user-visible text; zh when the OS UI culture or settings.ini asks for it.
internal static class Strings
{
    private static bool zh;
    internal static bool Chinese { get { return zh; } }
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
    internal static string HideBot { get { return zh ? "隐藏 Grok Bot" : "Hide Grok Bot"; } }
    internal static string LaunchBot { get { return zh ? "启动 Grok Bot" : "Start Grok Bot"; } }
    internal static string FreeMemory { get { return zh ? "释放内存" : "Free memory"; } }
    internal static string SettingsMenu { get { return zh ? "设置" : "Settings"; } }
    internal static string HideCaption { get { return zh ? "这些操作改为隐藏到托盘" : "Hide to tray instead of"; } }
    internal static string OnMinimize { get { return zh ? "最小化" : "Minimizing"; } }
    internal static string OnClose { get { return zh ? "关闭窗口" : "Closing the window"; } }
    internal static string OnCtrlW { get { return zh ? "快捷键关闭" : "Closing by shortcut"; } }
    internal static string AfterHideCaption { get { return zh ? "隐藏之后" : "While hidden"; } }
    internal static string TrimAfter(int minutes) { return zh ? "满 " + minutes + " 分钟自动释放内存" : "Free memory after " + minutes + " min"; }
    internal static string LoginCaption { get { return zh ? "登录 Windows 时" : "When I sign in to Windows"; } }
    internal static string LoginOff { get { return zh ? "什么都不做" : "Do nothing"; } }
    internal static string LoginWatch { get { return zh ? "等 Grok Bot 打开再出现" : "Wait until Grok Bot opens"; } }
    internal static string LoginAutostart { get { return zh ? "启动 Grok Bot 并藏到托盘" : "Start Grok Bot hidden in the tray"; } }
    internal static string QuitBot { get { return zh ? "退出 Grok Bot" : "Quit Grok Bot"; } }
    internal static string QuitBotNote { get { return zh ? "保留托盘" : "Keep tray"; } }
    internal static string ExitTray { get { return zh ? "全部退出" : "Quit both"; } }
    internal static string Running { get { return zh ? "运行中" : "Running"; } }
    internal static string Hidden { get { return zh ? "已隐藏" : "Hidden"; } }
    internal static string NotRunning { get { return zh ? "未运行" : "Not running"; } }
    internal static string Launching { get { return zh ? "等待更新完成" : "Waiting for the update"; } }
    internal static string Quitting { get { return zh ? "正在退出" : "Quitting"; } }
    internal static string TipLaunching { get { return zh ? "Grok Bot · 等待更新完成后启动" : "Grok Bot · Starting once its update finishes"; } }
    internal static string QuitStalled { get { return zh ? "Grok Bot 还没有退出。它可能在等你确认，或开启了自己的“在系统托盘中显示”。" : "Grok Bot is still running. It may be waiting for you, or its own \"Show in system tray\" setting is on."; } }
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
    // Any Electron top-level window; the numeric suffix is Chromium's to change.
    private const string WindowClassPrefix = "Chrome_WidgetWin_";
    private const string TitlePrefix = "Grok Bot";
    private const int FrameStyle = 0x00040000 | 0x00020000; // WS_THICKFRAME | WS_MINIMIZEBOX
    private const int ToolWindow = 0x80;

    internal static bool TitleMatches(string title)
    {
        return title.StartsWith(TitlePrefix, StringComparison.OrdinalIgnoreCase);
    }
    // Titled like the app, or shaped like a main window: resizable and minimizable. Pop-ups, overlays and helpers are neither.
    private static bool IsCandidateHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Class(hwnd).StartsWith(WindowClassPrefix, StringComparison.Ordinal) ||
            Native.GetWindow(hwnd, 4) != IntPtr.Zero || (Native.GetWindowLong(hwnd, -20) & ToolWindow) != 0) return false;
        string title = Title(hwnd);
        return title.Length > 0 && (TitleMatches(title) || Framed(hwnd));
    }
    private static bool Framed(IntPtr hwnd) { return (Native.GetWindowLong(hwnd, -16) & FrameStyle) == FrameStyle; }
    internal static string ImagePath(IntPtr process)
    {
        StringBuilder path = new StringBuilder(2048); int length = path.Capacity;
        return Native.QueryFullProcessImageName(process, 0, path, ref length) ? path.ToString() : "";
    }
    internal static bool IsBotWindow(IntPtr hwnd)
    {
        if (!IsCandidateHandle(hwnd)) return false;
        uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
        IntPtr process = Native.OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return false;
        try { return BotLocator.Matches(ImagePath(process)); }
        finally { Native.CloseHandle(process); }
    }
    internal static List<string> Describe()
    {
        List<string> lines = new List<string>();
        Native.EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
        {
            uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
            IntPtr process = Native.OpenProcess(0x1000, false, pid);
            if (process == IntPtr.Zero) return true;
            try
            {
                if (BotLocator.Matches(ImagePath(process)))
                    lines.Add(Hex(hwnd) + " pid=" + pid + " class=" + Class(hwnd) + " title=" + Title(hwnd) +
                        " style=0x" + Native.GetWindowLong(hwnd, -16).ToString("X") + " exstyle=0x" + Native.GetWindowLong(hwnd, -20).ToString("X") +
                        " visible=" + Native.IsWindowVisible(hwnd) + " main=" + IsCandidateHandle(hwnd));
            }
            finally { Native.CloseHandle(process); }
            return true;
        }, IntPtr.Zero);
        return lines;
    }

    internal static bool Valid(WindowInfo w)
    {
        if (w == null || !w.Alive() || !Native.IsWindow(w.Handle)) return false;
        uint pid; Native.GetWindowThreadProcessId(w.Handle, out pid);
        return pid == w.Pid;
    }
    // Prefers the window titled "Grok Bot"; a retitled app is still found by its shape. The result stays
    // provisional until a titled window is seen, so a sign-in window cannot keep the main one out.
    internal static WindowInfo Find(WindowInfo cached)
    {
        bool cachedValid = Valid(cached);
        if (cachedValid && TitleMatches(Title(cached.Handle))) return cached;
        WindowInfo best = null; long bestScore = -1;
        Native.EnumWindows(delegate(IntPtr hwnd, IntPtr unused)
        {
            if (!IsCandidateHandle(hwnd)) return true;
            uint pid; Native.GetWindowThreadProcessId(hwnd, out pid);
            IntPtr process = Native.OpenProcess(0x100000 | 0x1000, false, pid);
            if (process == IntPtr.Zero) return true;
            long score = BotLocator.Matches(ImagePath(process)) ? Score(hwnd) : -1;
            if (score > bestScore)
            {
                if (best != null) best.Dispose();
                best = new WindowInfo(hwnd, (int)pid, process); bestScore = score;
            }
            else Native.CloseHandle(process);
            return true;
        }, IntPtr.Zero);
        if (!cachedValid) return best;
        if (best != null && best.Handle != cached.Handle && TitleMatches(Title(best.Handle))) return best;
        if (best != null) best.Dispose();
        return cached;
    }
    private static long Score(IntPtr hwnd)
    {
        string title = Title(hwnd);
        Native.RECT r = Native.RestoredRect(hwnd); // A minimized main window must not lose to an open chat pop-out.
        long area = Math.Max(0L, (long)r.Right - r.Left) * Math.Max(0L, (long)r.Bottom - r.Top);
        return (TitleMatches(title) ? 1L << 62 : 0) + (Framed(hwnd) ? 1L << 61 : 0) +
            (string.Equals(title, TitlePrefix, StringComparison.OrdinalIgnoreCase) ? 1L << 60 : 0) + Math.Min(area, (1L << 60) - 1);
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
    private readonly Settings settings = Program.Config;
    private readonly Control dispatcher = new Control();
    private readonly NotifyIcon tray = new NotifyIcon();
    private readonly TrayMenu menu;
    private readonly System.Windows.Forms.Timer monitor = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer startup = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer selfTrim = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer botTrim = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer revealWait = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer exitWait = new System.Windows.Forms.Timer();
    private readonly System.Windows.Forms.Timer launchRetry = new System.Windows.Forms.Timer();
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
    private Icon botIcon, grayIcon;
    private string iconKey;
    private IntPtr foregroundHook;
    private volatile WindowInfo current;
    private volatile bool bypass;
    private int stopped;
    private DateTime startupDeadline, attachedAt, hiddenSince, launchDeadline;
    private bool pendingSilent, trimmedHidden, readingMemory, wasVisible, dormant, exitTrayAfterBot;

    internal TrayContext(StartupMode mode)
    {
        Log.Write("Starting " + Application.ProductVersion + "; mode=" + mode + "; closeDetect=" + Settings.FormatCloseDetect(settings.CloseDetect));
        Log.Write("Bot path: " + (BotLocator.ImagePath == null ? "not found (comparing process image name only)" : BotLocator.ImagePath) + "; source=" + BotLocator.Source);
        settings.Save();
        LoginStartup.Repair();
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
            menu = new TrayMenu(settings);
            menu.ToggleWindow += delegate
            {
                CancelSilent(); RefreshWindow(); WindowInfo w = current;
                if (Shown(w)) Hide(w, "tray menu"); else ShowKnown(w);
            };
            menu.FreeMemory += delegate { ReadMemory(true); };
            menu.SettingsChanged += delegate { settings.Save(); UpdateState(); ArmBotTrim(); };
            menu.QuitBot += delegate { QuitBot(false); };
            menu.QuitAll += delegate { RequestExitAll(); };
            menu.Strip.Opening += delegate { UpdateMenu(); };
            menu.Strip.Closed += delegate { ScheduleSelfTrim(5000); };
            LoadIcons();
            menu.Update(BotState.NotRunning, BotLocator.Version, BotLocator.Stamp()); // Load its fonts and icon now, not on the first click.
            tray.Icon = botIcon; tray.ContextMenuStrip = menu.Strip;
            // NotifyIcon places the menu by its size before Opening fires.
            tray.MouseDown += delegate(object sender, MouseEventArgs e) { if (e.Button == MouseButtons.Right) UpdateMenu(); };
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
                tray.ShowBalloonTip(10000, "GrokTray", Strings.QuitStalled, ToolTipIcon.Info);
            };
            // Trimming stalls this process, and with it every mouse move, while an input hook is installed.
            selfTrim.Tick += delegate { selfTrim.Stop(); if (!hooks.Wanted) TrimSelf(); };
            launchRetry.Interval = 1000;
            launchRetry.Tick += delegate { launchRetry.Stop(); TryLaunch(); UpdateState(); };
            botTrim.Tick += delegate
            {
                botTrim.Stop();
                if (current != null && !Native.IsWindowVisible(current.Handle) && !trimmedHidden && settings.TrimAfterMinutes > 0)
                {
                    if ((DateTime.UtcNow - hiddenSince).TotalMinutes < settings.TrimAfterMinutes) ArmBotTrim();
                    else { trimmedHidden = true; ReadMemory(true); }
                }
            };
            startup.Interval = 300;
            startup.Tick += delegate
            {
                RefreshWindow();
                if (launchRetry.Enabled) startupDeadline = DateTime.UtcNow.AddSeconds(60);
                if (current != null)
                {
                    // A sign-in window may come first; give the main window a moment to replace it.
                    if (attachedAt == DateTime.MinValue) attachedAt = DateTime.UtcNow;
                    if (pendingSilent && !BotWindows.TitleMatches(BotWindows.Title(current.Handle)) && DateTime.UtcNow < attachedAt.AddSeconds(5)) return;
                    if (pendingSilent) Hide(current, "silent startup");
                    CancelSilent();
                }
                else if (DateTime.UtcNow >= startupDeadline) { CancelSilent(); Log.Write("Startup wait: no main window after 60s"); }
            };
            SystemEvents.SessionEnding += OnSessionEnding;
            SystemEvents.SessionEnded += OnSessionEnded;
            SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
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
    private void LoadIcons()
    {
        int size = (int)Math.Round(16 * Native.TaskbarDpi() / 96.0);
        string stamp = BotLocator.Stamp(), key = stamp + "|" + size;
        if (key == iconKey || (stamp.Length == 0 && botIcon != null)) return;
        Icon loaded = stamp.Length == 0 ? null : Native.LoadIcon(BotLocator.ImagePath, size);
        if (loaded == null) loaded = (Icon)SystemIcons.Application.Clone();
        Icon oldBot = botIcon, oldGray = grayIcon;
        botIcon = loaded; grayIcon = GrayIcon(loaded); iconKey = key;
        tray.Icon = current == null ? grayIcon : botIcon;
        if (oldBot != null) oldBot.Dispose();
        if (oldGray != null) oldGray.Dispose();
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
            lock (hiddenGate)
            {
                // Once another window takes over, nothing would bring a hidden one back.
                if (found != null && hidden.Contains(old) && BotWindows.Valid(old)) Native.ShowWindowAsync(old.Handle, 8);
                hidden.Remove(old);
            }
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
                launchRetry.Stop();
                LoadIcons();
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
        bool visible = Shown(w);
        bool foreground = w != null && Native.GetAncestor(Native.GetForegroundWindow(), 2) == w.Handle;
        if (wasVisible && !visible) ScheduleSelfTrim(5000);
        wasVisible = visible;
        hooks.SetDesired(!bypass && visible && (settings.Close || settings.Minimize), !bypass && foreground && (settings.Close || settings.CtrlW));
        tray.Icon = w == null ? grayIcon : botIcon;
        tray.Text = w == null ? (launchRetry.Enabled ? Strings.TipLaunching : Strings.TipNotRunning) : visible ? Strings.TipRunning : Strings.TipHidden;
        if (w != null && !Native.IsWindowVisible(w.Handle))
        { if (hiddenSince == DateTime.MinValue) { hiddenSince = DateTime.UtcNow; trimmedHidden = false; ArmBotTrim(); } }
        else { hiddenSince = DateTime.MinValue; trimmedHidden = false; botTrim.Stop(); }
    }
    private static bool Shown(WindowInfo w) { return w != null && Native.IsWindowVisible(w.Handle) && !Native.IsIconic(w.Handle); }
    private void UpdateMenu()
    {
        RefreshWindow();
        BotState state = current == null ? (launchRetry.Enabled ? BotState.Launching : BotState.NotRunning)
            : bypass ? BotState.Quitting : Shown(current) ? BotState.Running : BotState.Hidden;
        menu.Update(state, BotLocator.Version, BotLocator.Stamp());
        if (current != null) ReadMemory(false);
    }
    private void ReadMemory(bool trim)
    {
        if (readingMemory && !trim) return;
        readingMemory = true;
        ThreadPool.QueueUserWorkItem(delegate
        {
            string text = "";
            try { text = BotMemory.Format(BotMemory.Measure(trim)); }
            catch (Exception ex) { Log.Write("Bot memory: " + ex.Message); }
            Dispatch(delegate { readingMemory = false; menu.SetMemory(text); });
        });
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
        if (hwnd != w.Handle)
        {
            if (evt == 0x8002 && objectId == 0 && childId == 0 && !BotWindows.TitleMatches(BotWindows.Title(w.Handle))) Dispatch(RefreshWindow);
            return;
        }
        if (evt == 0x16) { if (settings.Minimize && !bypass) DispatchHide(w, "EVENT_SYSTEM_MINIMIZESTART"); }
        else if (objectId == 0 && childId == 0)
        {
            if (evt == 0x8001) Dispatch(RefreshWindow);
            else UpdateState();
        }
    }
    private static bool IsFrontmostApp(WindowInfo w)
    {
        if (w == null || !Native.IsWindowVisible(w.Handle) || Native.IsIconic(w.Handle))
        return false;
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
            return frontmost;
        }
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
        launchDeadline = DateTime.UtcNow.AddSeconds(60);
        bool started = TryLaunch();
        UpdateState();
        return started;
    }
    // Grok Bot's updater takes the exe away for a few seconds; wait for it instead of reporting a failure.
    private bool TryLaunch()
    {
        launchRetry.Stop();
        BotLocator.Resolve();
        if (BotLocator.ImagePath == null) { Log.Write("Launch skipped: Grok Bot path unknown"); MessageBox.Show(Strings.BotPathMissing, "GrokTray"); return false; }
        try
        {
            ProcessStartInfo psi = new ProcessStartInfo(BotLocator.ImagePath) { UseShellExecute = true, ErrorDialog = false };
            if (!string.IsNullOrEmpty(settings.BotArgs)) psi.Arguments = settings.BotArgs;
            using (Process p = Process.Start(psi)) { }
            Log.Write(string.IsNullOrEmpty(settings.BotArgs) ? "Launched Grok Bot" : "Launched Grok Bot with custom botArgs");
            return true;
        }
        catch (Win32Exception ex)
        {
            if (BeingReplaced(ex.NativeErrorCode) && DateTime.UtcNow < launchDeadline)
            {
                Log.Write("Grok Bot is being updated (Win32=" + ex.NativeErrorCode + "); retrying");
                launchRetry.Start();
                return true;
            }
            Log.Write("Launch error: " + ex); MessageBox.Show(Strings.LaunchFailed(ex.Message), "GrokTray"); return false;
        }
    }
    private static bool BeingReplaced(int error)
    {
        switch (error)
        {
            case 2: case 3: // file or path not found
            case 5: case 32: // access denied, sharing violation
            case 193: return true; // half-written exe
            default: return false;
        }
    }
    private void Show(WindowInfo w)
    {
        Native.ShowWindowAsync(w.Handle, Native.IsIconic(w.Handle) ? 9 : 5);
        lock (hiddenGate) hidden.RemoveAll(delegate(WindowInfo h) { return h == w; });
        hiddenSince = DateTime.MinValue; botTrim.Stop();
    }
    private void Hide(WindowInfo w, string reason)
    {
        lock (hiddenGate)
        {
            if (bypass || Volatile.Read(ref stopped) != 0 || !BotWindows.Valid(w)) return;
            if (!hidden.Contains(w)) hidden.Add(w);
            Native.ShowWindowAsync(w.Handle, 0);
        }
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
    private void ScheduleSelfTrim(int delay) { selfTrim.Stop(); selfTrim.Interval = delay; selfTrim.Start(); }
    private static void TrimSelf() { GC.Collect(); GC.WaitForPendingFinalizers(); Native.SetProcessWorkingSetSize(Native.GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1)); }
    private void OnDisplayChanged(object sender, EventArgs e) { Dispatch(LoadIcons); }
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
        monitor.Stop(); startup.Stop(); selfTrim.Stop(); botTrim.Stop(); revealWait.Stop(); exitWait.Stop(); launchRetry.Stop();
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
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged; Application.ApplicationExit -= OnApplicationExit;
            monitor.Dispose(); startup.Dispose(); selfTrim.Dispose(); botTrim.Dispose(); revealWait.Dispose(); exitWait.Dispose(); launchRetry.Dispose();
            if (wakeRegistration != null) wakeRegistration.Unregister(null); if (wake != null) wake.Dispose();
            if (exitRequest != null) exitRequest.Dispose();
            if (exitTrayOnlyRequest != null) exitTrayOnlyRequest.Dispose();
            tray.Visible = false; tray.Dispose(); if (menu != null) menu.Dispose(); dispatcher.Dispose();
            if (botIcon != null) botIcon.Dispose(); if (grayIcon != null) grayIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class BotMemory
{
    internal static string Format(ulong bytes) { return bytes >= 1073741824 ? (bytes / 1073741824.0).ToString("F1") + " GB" : (bytes / 1048576.0).ToString("F0") + " MB"; }
    // Working set of every Grok Bot process; after trimming, what is left of it.
    internal static ulong Measure(bool trim)
    {
        string image = BotLocator.ImagePath;
        if (image == null) return 0;
        ulong before = 0, after = 0;
        foreach (Process process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(image)))
        {
            int pid = process.Id;
            process.Dispose();
            IntPtr handle = Native.OpenProcess(trim ? 0x1100u : 0x1000u, false, (uint)pid);
            if (handle == IntPtr.Zero) { if (trim) Log.Write("Trim OpenProcess failed pid=" + pid + ": " + Marshal.GetLastWin32Error()); continue; }
            try
            {
                if (!string.Equals(BotWindows.ImagePath(handle), image, StringComparison.OrdinalIgnoreCase)) continue;
                before += WorkingSet(handle);
                if (!trim) continue;
                if (!Native.K32EmptyWorkingSet(handle)) Log.Write("EmptyWorkingSet failed pid=" + pid + ": " + Marshal.GetLastWin32Error());
                after += WorkingSet(handle);
            }
            finally { Native.CloseHandle(handle); }
        }
        if (trim) Log.Write("Grok Bot working set: " + Format(before) + " -> " + Format(after));
        return trim ? after : before;
    }
    private static ulong WorkingSet(IntPtr process)
    {
        Native.PROCESS_MEMORY_COUNTERS counters = new Native.PROCESS_MEMORY_COUNTERS();
        counters.Size = (uint)Marshal.SizeOf(typeof(Native.PROCESS_MEMORY_COUNTERS));
        return Native.K32GetProcessMemoryInfo(process, ref counters, counters.Size) ? counters.WorkingSetSize.ToUInt64() : 0;
    }
}

// The per-user Run entry behind "When I sign in to Windows".
internal static class LoginStartup
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "GrokTray";

    internal static LoginMode Read()
    {
        string exe;
        LoginMode mode = Parse(out exe);
        return mode == LoginMode.Off || string.Equals(exe, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) ? mode : LoginMode.OtherCopy;
    }
    // The entry names a folder. Point it here again after GrokTray was moved, but leave another live copy alone.
    internal static void Repair()
    {
        string exe;
        LoginMode mode = Parse(out exe);
        if ((mode == LoginMode.Watch || mode == LoginMode.Autostart) && !File.Exists(exe)) { Log.Write("Login entry pointed to a missing file: " + exe); Write(mode); }
    }
    private static LoginMode Parse(out string exe)
    {
        exe = "";
        try
        {
            using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string raw = key == null ? null : key.GetValue(RunValue) as string;
                if (string.IsNullOrEmpty(raw)) return LoginMode.Off;
                Match match = Regex.Match(raw, "^\\s*\"([^\"]+)\"\\s+(\\S+)\\s*$");
                exe = match.Groups[1].Value;
                switch (match.Groups[2].Value)
                {
                    case "--watch": return LoginMode.Watch;
                    case "--autostart": return LoginMode.Autostart;
                    default: Log.Write("Unrecognized login entry: " + raw); return LoginMode.OtherCopy;
                }
            }
        }
        catch (Exception ex) { Log.Write("Read login mode: " + ex.Message); return LoginMode.Off; }
    }
    internal static void Write(LoginMode mode)
    {
        try
        {
            using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                string exe = "\"" + Application.ExecutablePath + "\"";
                switch (mode)
                {
                    case LoginMode.Off: key.DeleteValue(RunValue, false); break;
                    case LoginMode.Watch: key.SetValue(RunValue, exe + " --watch", RegistryValueKind.String); break;
                    case LoginMode.Autostart: key.SetValue(RunValue, exe + " --autostart", RegistryValueKind.String); break;
                    default: throw new ArgumentOutOfRangeException("mode", mode, "Unsupported LoginMode");
                }
            }
            Log.Write("LoginMode=" + mode);
        }
        catch (Exception ex) { Log.Write("LoginMode error: " + ex); MessageBox.Show(ex.Message, "GrokTray"); }
    }
}

internal enum BotState { NotRunning, Launching, Running, Hidden, Quitting }
internal enum RowKind { Header, Command, Submenu, Toggle, Choice, Caption }

internal sealed class MenuRow : ToolStripMenuItem
{
    internal readonly RowKind Kind;
    internal string Note = "";
    internal bool Strong, StaysOpen;
    internal MenuRow(RowKind kind, string text) : base(text)
    {
        Kind = kind; AutoSize = false; Margin = Padding.Empty; Padding = Padding.Empty;
        Enabled = kind != RowKind.Header && kind != RowKind.Caption;
        StaysOpen = kind == RowKind.Toggle || kind == RowKind.Choice;
    }
}

internal sealed class TrayMenu : IDisposable
{
    internal readonly ContextMenuStrip Strip = new ContextMenuStrip();
    internal event Action ToggleWindow, FreeMemory, SettingsChanged, QuitBot, QuitAll;
    private readonly Settings settings;
    private readonly MenuRenderer renderer = new MenuRenderer();
    private readonly MenuRow header = new MenuRow(RowKind.Header, "Grok Bot");
    private readonly MenuRow window, memory, quit, loginOff, loginWatch, loginAutostart;
    private readonly ToolStripDropDownMenu options;
    private string iconKey;

    internal TrayMenu(Settings settings)
    {
        this.settings = settings;
        Prepare(Strip);
        Strip.Items.Add(header);
        Strip.Items.Add(new ToolStripSeparator());
        window = Command(Strings.ShowBot, delegate { ToggleWindow(); }); window.Strong = true;
        memory = Command(Strings.FreeMemory, delegate { FreeMemory(); }); memory.StaysOpen = true;
        MenuRow submenu = new MenuRow(RowKind.Submenu, Strings.SettingsMenu);
        Strip.Items.Add(submenu);
        Strip.Items.Add(new ToolStripSeparator());
        quit = Command(Strings.QuitBot, delegate { QuitBot(); }); quit.Note = Strings.QuitBotNote;
        Command(Strings.ExitTray, delegate { QuitAll(); });

        options = (ToolStripDropDownMenu)submenu.DropDown;
        Prepare(options);
        Caption(Strings.HideCaption);
        Toggle(Strings.OnMinimize, "", settings.Minimize, delegate(bool on) { settings.Minimize = on; });
        Toggle(Strings.OnClose, "✕  Alt+F4", settings.Close, delegate(bool on) { settings.Close = on; });
        Toggle(Strings.OnCtrlW, "Ctrl+W", settings.CtrlW, delegate(bool on) { settings.CtrlW = on; });
        options.Items.Add(new ToolStripSeparator());
        Caption(Strings.AfterHideCaption);
        int minutes = settings.TrimAfterMinutes > 0 ? settings.TrimAfterMinutes : 10;
        Toggle(Strings.TrimAfter(minutes), "", settings.TrimAfterMinutes > 0, delegate(bool on) { settings.TrimAfterMinutes = on ? minutes : 0; });
        options.Items.Add(new ToolStripSeparator());
        Caption(Strings.LoginCaption);
        loginOff = Choice(Strings.LoginOff, LoginMode.Off);
        loginWatch = Choice(Strings.LoginWatch, LoginMode.Watch);
        loginAutostart = Choice(Strings.LoginAutostart, LoginMode.Autostart);
    }
    private void Prepare(ToolStripDropDownMenu strip)
    {
        strip.Renderer = renderer;
        strip.ShowImageMargin = false; strip.ShowCheckMargin = false; strip.ShowItemToolTips = false;
        strip.HandleCreated += delegate { renderer.Frame(strip.Handle); };
        bool keepOpen = false;
        strip.ItemClicked += delegate(object sender, ToolStripItemClickedEventArgs e) { MenuRow row = e.ClickedItem as MenuRow; keepOpen = row != null && row.StaysOpen; };
        strip.Closing += delegate(object sender, ToolStripDropDownClosingEventArgs e)
        {
            if (e.CloseReason == ToolStripDropDownCloseReason.ItemClicked && keepOpen) e.Cancel = true;
            keepOpen = false;
        };
    }
    private MenuRow Command(string text, Action run)
    {
        MenuRow row = new MenuRow(RowKind.Command, text);
        row.Click += delegate { run(); };
        Strip.Items.Add(row);
        return row;
    }
    private void Caption(string text) { options.Items.Add(new MenuRow(RowKind.Caption, text)); }
    private void Toggle(string text, string note, bool on, Action<bool> set)
    {
        MenuRow row = new MenuRow(RowKind.Toggle, text) { Checked = on, CheckOnClick = true, Note = note };
        row.CheckedChanged += delegate { set(row.Checked); SettingsChanged(); };
        options.Items.Add(row);
    }
    private MenuRow Choice(string text, LoginMode mode)
    {
        MenuRow row = new MenuRow(RowKind.Choice, text);
        row.Click += delegate { LoginStartup.Write(mode); SyncLogin(); };
        options.Items.Add(row);
        return row;
    }
    private void SyncLogin()
    {
        LoginMode mode = LoginStartup.Read();
        loginOff.Checked = mode == LoginMode.Off;
        loginWatch.Checked = mode == LoginMode.Watch;
        loginAutostart.Checked = mode == LoginMode.Autostart;
    }
    internal void Update(BotState state, string version, string iconStamp)
    {
        bool present = state != BotState.NotRunning && state != BotState.Launching;
        string status;
        switch (state)
        {
            case BotState.NotRunning: status = Strings.NotRunning; window.Text = Strings.LaunchBot; break;
            case BotState.Launching: status = Strings.Launching; window.Text = Strings.LaunchBot; break;
            case BotState.Running: status = Strings.Running; window.Text = Strings.HideBot; break;
            case BotState.Hidden: status = Strings.Hidden; window.Text = Strings.ShowBot; break;
            case BotState.Quitting: status = Strings.Quitting; window.Text = Strings.ShowBot; break;
            default: throw new ArgumentOutOfRangeException("state", state, "Unsupported BotState");
        }
        header.Note = version.Length == 0 ? status : status + "  ·  " + version;
        header.AccessibleName = "Grok Bot, " + header.Note;
        window.Enabled = state != BotState.Launching && state != BotState.Quitting;
        memory.Enabled = present;
        if (!present) memory.Note = "";
        quit.Enabled = present && state != BotState.Quitting;
        SyncLogin();
        float scale = Native.CursorDpi() / 96f;
        renderer.Refresh(scale, present);
        string key = iconStamp + "|" + scale;
        if (key != iconKey && iconStamp.Length > 0)
        { renderer.SetIcon(Native.LoadIcon(BotLocator.ImagePath, renderer.Px(28))); iconKey = key; }
        Arrange(Strip, 232); Arrange(options, 248);
    }
    internal void SetMemory(string text) { if (memory.Enabled) { memory.Note = text; memory.Invalidate(); } }
    private void Arrange(ToolStripDropDownMenu strip, int minimum)
    {
        strip.SuspendLayout();
        strip.AutoSize = false; // Automatic sizing measures plain text and would cut off notes and marks.
        strip.BackColor = renderer.Background;
        strip.Padding = new Padding(0, renderer.Px(4), 0, renderer.Px(4));
        int width = renderer.Px(minimum);
        foreach (ToolStripItem item in strip.Items) { MenuRow row = item as MenuRow; if (row != null) width = Math.Max(width, renderer.WidthOf(row)); }
        int height = strip.Padding.Vertical;
        foreach (ToolStripItem item in strip.Items)
        {
            item.AutoSize = false; item.Margin = Padding.Empty;
            item.Size = new Size(width, renderer.HeightOf(item as MenuRow));
            height += item.Height;
        }
        strip.Size = new Size(width, height);
        strip.ResumeLayout(true);
        if (strip.IsHandleCreated) renderer.Frame(strip.Handle);
    }
    public void Dispose() { Strip.Dispose(); renderer.Dispose(); }
}

internal sealed class MenuRenderer : ToolStripRenderer, IDisposable
{
    private const TextFormatFlags TextFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    private const int Edge = 16, CheckedText = 38, NoteGap = 28;
    private readonly string family = FontFamilyName();
    private float scale;
    private Font normal, strong, title, small;
    private Bitmap icon;
    private bool active, ownBorder;
    private Color text, dim, hover, line, border, dot;
    internal Color Background { get; private set; }

    internal int Px(double value) { return (int)Math.Round(value * scale); }
    private static string FontFamilyName()
    {
        string wanted = Strings.Chinese ? "Microsoft YaHei UI" : "Segoe UI";
        using (Font probe = new Font(wanted, 9)) return probe.Name; // GDI+ substitutes a default when the family is missing.
    }
    internal void Refresh(float newScale, bool botActive)
    {
        active = botActive;
        if (newScale != scale)
        {
            scale = newScale;
            DisposeFonts();
            normal = new Font(family, Px(13), GraphicsUnit.Pixel);
            strong = new Font(family, Px(13), FontStyle.Bold, GraphicsUnit.Pixel);
            title = new Font(family, Px(15), FontStyle.Bold, GraphicsUnit.Pixel);
            small = new Font(family, Px(12), GraphicsUnit.Pixel);
        }
        if (SystemInformation.HighContrast)
        {
            Background = SystemColors.Menu; text = SystemColors.MenuText; dim = SystemColors.GrayText;
            hover = SystemColors.Highlight; line = border = SystemColors.MenuText; dot = SystemColors.MenuText;
            return;
        }
        bool light = true;
        using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
            if (key != null) light = !0.Equals(key.GetValue("AppsUseLightTheme"));
        if (light)
        {
            Background = Color.FromArgb(249, 249, 249); text = Color.FromArgb(27, 27, 27); dim = Color.FromArgb(105, 105, 105);
            hover = Color.FromArgb(237, 237, 237); line = Color.FromArgb(232, 232, 232); border = Color.FromArgb(214, 214, 214); dot = Color.FromArgb(21, 128, 61);
        }
        else
        {
            Background = Color.FromArgb(36, 36, 36); text = Color.FromArgb(243, 243, 243); dim = Color.FromArgb(158, 158, 158);
            hover = Color.FromArgb(52, 52, 52); line = Color.FromArgb(50, 50, 50); border = Color.FromArgb(62, 62, 62); dot = Color.FromArgb(108, 203, 95);
        }
    }
    // Windows 11 rounds and outlines the menu itself; earlier versions refuse and the outline is painted here.
    internal void Frame(IntPtr handle)
    {
        int corner = 2, color = ColorTranslator.ToWin32(border);
        Native.DwmSetWindowAttribute(handle, 33, ref corner, 4);
        ownBorder = Native.DwmSetWindowAttribute(handle, 34, ref color, 4) != 0;
    }
    internal void SetIcon(Icon source)
    {
        if (icon != null) icon.Dispose();
        icon = null;
        if (source != null) using (source) icon = source.ToBitmap();
    }
    internal int HeightOf(MenuRow row)
    {
        if (row == null) return Px(9);
        return Px(row.Kind == RowKind.Header ? 56 : row.Kind == RowKind.Caption ? 28 : 32);
    }
    internal int WidthOf(MenuRow row)
    {
        if (row.Kind == RowKind.Header) return Px(Edge + 40 + Edge) + Math.Max(Measure(row.Text, title), Px(13) + Measure(row.Note, small));
        int note = row.Note.Length == 0 ? 0 : Px(NoteGap) + Measure(row.Note, small);
        return Px(TextLeft(row) + Edge) + Measure(row.Text, FontOf(row)) + note;
    }
    private static int TextLeft(MenuRow row) { return row.Kind == RowKind.Toggle || row.Kind == RowKind.Choice ? CheckedText : Edge; }
    private Font FontOf(MenuRow row) { return row.Kind == RowKind.Caption ? small : row.Strong ? strong : normal; }
    private static int Measure(string value, Font font) { return TextRenderer.MeasureText(value, font, new Size(int.MaxValue, int.MaxValue), TextFlags).Width; }

    protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Background); }
    protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
    { if (ownBorder) using (Pen pen = new Pen(border)) e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1); }
    protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
    { using (Brush brush = new SolidBrush(line)) e.Graphics.FillRectangle(brush, Px(Edge), e.Item.Height / 2, e.Item.Width - Px(2 * Edge), Math.Max(1, Px(0.5))); }
    protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    protected override void OnRenderItemImage(ToolStripItemImageRenderEventArgs e) { }
    protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }
    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e) { }
    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) { }
    protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
    {
        MenuRow row = (MenuRow)e.Item;
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        if (row.Kind == RowKind.Header) { DrawHeader(g, row); return; }
        bool selected = row.Enabled && (row.Selected || (row.HasDropDownItems && row.DropDown.Visible));
        if (selected) FillRounded(g, new Rectangle(Px(4), Px(1), row.Width - Px(8), row.Height - Px(2)), Px(8));
        bool contrast = selected && SystemInformation.HighContrast;
        Color main = contrast ? SystemColors.HighlightText : row.Enabled ? text : dim, side = contrast ? main : dim;
        if (row.Checked) DrawMark(g, row, main);
        int left = Px(TextLeft(row)), right = row.Width - Px(Edge);
        Rectangle bounds = new Rectangle(left, row.Kind == RowKind.Caption ? Px(4) : 0, right - left, row.Height - (row.Kind == RowKind.Caption ? Px(4) : 0));
        TextRenderer.DrawText(g, row.Text, FontOf(row), bounds, main, TextFlags);
        if (row.Note.Length > 0) TextRenderer.DrawText(g, row.Note, small, bounds, side, (TextFlags & ~TextFormatFlags.Left) | TextFormatFlags.Right);
        if (row.Kind == RowKind.Submenu) Stroke(g, side, 1.2f, right - 4 * scale, row.Height / 2f - 4 * scale, right, row.Height / 2f, right - 4 * scale, row.Height / 2f + 4 * scale);
    }
    private void DrawHeader(Graphics g, MenuRow row)
    {
        int left = Px(Edge), top = (row.Height - Px(28)) / 2, textLeft = left + Px(40);
        if (icon != null) g.DrawImage(icon, new Rectangle(left, top, Px(28), Px(28)));
        TextRenderer.DrawText(g, row.Text, title, new Rectangle(textLeft, Px(8), row.Width - textLeft, Px(22)), text, TextFlags);
        Rectangle status = new Rectangle(textLeft, Px(30), row.Width - textLeft, Px(18));
        float size = 7 * scale, y = status.Top + (status.Height - size) / 2f + 0.5f * scale;
        using (Brush brush = new SolidBrush(active ? dot : dim)) g.FillEllipse(brush, textLeft, y, size, size);
        status.X += Px(13); status.Width -= Px(13);
        TextRenderer.DrawText(g, row.Note, small, status, dim, TextFlags);
    }
    private void DrawMark(Graphics g, MenuRow row, Color color)
    {
        float x = 22 * scale, y = row.Height / 2f;
        if (row.Kind == RowKind.Toggle) { Stroke(g, color, 1.5f, x - 5 * scale, y + 0.2f * scale, x - 1.5f * scale, y + 3.7f * scale, x + 5.5f * scale, y - 3.8f * scale); return; }
        using (Brush brush = new SolidBrush(color)) g.FillEllipse(brush, x - 3 * scale, y - 3 * scale, 6 * scale, 6 * scale);
    }
    private void Stroke(Graphics g, Color color, float width, float x1, float y1, float x2, float y2, float x3, float y3)
    {
        using (Pen pen = new Pen(color, width * scale) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            g.DrawLines(pen, new PointF[] { new PointF(x1, y1), new PointF(x2, y2), new PointF(x3, y3) });
    }
    private void FillRounded(Graphics g, Rectangle r, int d)
    {
        using (GraphicsPath path = new GraphicsPath()) using (Brush brush = new SolidBrush(hover))
        {
            path.AddArc(r.Left, r.Top, d, d, 180, 90); path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90); path.CloseFigure();
            g.FillPath(brush, path);
        }
    }
    private void DisposeFonts() { foreach (Font font in new Font[] { normal, strong, title, small }) if (font != null) font.Dispose(); }
    public void Dispose() { DisposeFonts(); if (icon != null) icon.Dispose(); }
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
    private CaptionButton downHit;
    private volatile bool wantMouse, wantKey;
    private const uint ReconcileMessage = 0x8001;
    private const int HitMinimize = 8, HitClose = 20; // HTMINBUTTON, HTCLOSE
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
    internal bool Wanted { get { return wantMouse || wantKey; } }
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
        }
        else if (!mouse && mouseHook != IntPtr.Zero)
        { Native.UnhookWindowsHookEx(mouseHook); mouseHook = IntPtr.Zero; }
        if (key && keyHook == IntPtr.Zero)
        {
            keyHook = Native.SetWindowsHookEx(13, keyProc, Native.GetModuleHandle(null), 0);
            if (keyHook == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        else if (!key && keyHook != IntPtr.Zero)
        { Native.UnhookWindowsHookEx(keyHook); keyHook = IntPtr.Zero; }
    }
    private CaptionButton DetectButton(WindowInfo w, Native.POINT point, out string method)
    {
        method = "";
        if (Native.GetAncestor(Native.WindowFromPoint(point), 2) != w.Handle) return CaptionButton.None;
        IntPtr hit;
        if (Native.HitTest(w.Handle, point, out hit))
        {
            if (hit.ToInt64() == HitMinimize)
            {
                method = "hittest HTMINBUTTON";
                return settings.Minimize ? CaptionButton.Minimize : CaptionButton.None;
            }
            if (hit.ToInt64() == HitClose && settings.CloseDetect != CloseDetectMode.Geometry)
            {
                method = "hittest HTCLOSE";
                return settings.Close ? CaptionButton.Close : CaptionButton.None;
            }
        }
        if (!settings.Close || settings.CloseDetect == CloseDetectMode.HitTest) return CaptionButton.None;
        Native.RECT r;
        if (!Native.GetWindowRect(w.Handle, out r)) return CaptionButton.None;
        r = BotWindows.VisibleRect(w.Handle, r);
        double scale = Native.Dpi(w.Handle) / 96.0;
        if (point.X < r.Right - 46 * scale || point.X >= r.Right || point.Y < r.Top || point.Y >= r.Top + 51 * scale) return CaptionButton.None;
        // The measured corner is a guess about today's layout. Drop it once the app itself reports a close button nearby.
        if (settings.CloseDetect == CloseDetectMode.Auto && ReportsCloseButton(w, r, scale)) return CaptionButton.None;
        method = "geometry (closeDetect=" + Settings.FormatCloseDetect(settings.CloseDetect) + ")";
        return CaptionButton.Close;
    }
    private static bool ReportsCloseButton(WindowInfo w, Native.RECT r, double scale)
    {
        for (int y = 12; y <= 24; y += 12)
            for (int x = 23; x <= 69; x += 23)
            {
                IntPtr hit;
                if (!Native.HitTest(w.Handle, new Native.POINT(r.Right - (int)(x * scale), r.Top + (int)(y * scale)), out hit)) return false;
                if (hit.ToInt64() == HitClose) return true;
            }
        return false;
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
                CaptionButton hit = DetectButton(w, point, out method);
                if (hit != CaptionButton.None) { mouseDown = w; downMethod = method; downHit = hit; log("Intercept mouse down: " + method); return new IntPtr(1); }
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
    [StructLayout(LayoutKind.Sequential)] private struct WINDOWPLACEMENT { internal int Length, Flags, ShowCommand; internal POINT Minimum, Maximum; internal RECT Normal; }
    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hwnd, ref WINDOWPLACEMENT placement);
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
    // The size a window has, or returns to, when it is neither minimized nor hidden.
    internal static RECT RestoredRect(IntPtr hwnd)
    {
        WINDOWPLACEMENT placement = new WINDOWPLACEMENT();
        placement.Length = Marshal.SizeOf(typeof(WINDOWPLACEMENT));
        RECT rect;
        if (!GetWindowPlacement(hwnd, ref placement)) { GetWindowRect(hwnd, out rect); return rect; }
        if (IsZoomed(hwnd) || (placement.Flags & 2) != 0) // WPF_RESTORETOMAXIMIZED
        {
            MONITORINFO info = new MONITORINFO();
            info.Size = Marshal.SizeOf(typeof(MONITORINFO));
            if (GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)) return info.Work;
        }
        return placement.Normal;
    }
    internal static uint TaskbarDpi() { return Dpi(FindWindow("Shell_TrayWnd", null)); }
    internal static uint CursorDpi()
    {
        POINT p; uint x, y;
        try { if (GetCursorPos(out p) && GetDpiForMonitor(MonitorFromPoint(p, 2), 0, out x, out y) == 0) return x; }
        catch (EntryPointNotFoundException) { }
        return TaskbarDpi();
    }
    // The frame nearest the requested pixel size, so the icon stays sharp at any display scale.
    internal static Icon LoadIcon(string path, int size)
    {
        IntPtr[] handles = new IntPtr[1]; uint[] ids = new uint[1];
        if (PrivateExtractIcons(path, 0, size, size, handles, ids, 1, 0) != 1 || handles[0] == IntPtr.Zero) return null;
        try { using (Icon borrowed = Icon.FromHandle(handles[0])) return (Icon)borrowed.Clone(); }
        finally { DestroyIcon(handles[0]); }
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
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "PrivateExtractIconsW")] private static extern uint PrivateExtractIcons(string path, int index, int width, int height, IntPtr[] icons, uint[] ids, uint count, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, EntryPoint = "FindWindowW")] private static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(POINT point, uint flags);
    [DllImport("shcore.dll")] private static extern int GetDpiForMonitor(IntPtr monitor, int type, out uint x, out uint y);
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
