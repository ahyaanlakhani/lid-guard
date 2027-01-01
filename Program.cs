// LidGuard - full-screen password cover that keeps the PC running with the lid closed.
// Lives in the tray; a global shortcut (Ctrl+L by default) locks the screen.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Reflection.AssemblyTitle("LidGuard")]
[assembly: System.Reflection.AssemblyProduct("LidGuard")]
[assembly: System.Reflection.AssemblyVersion("1.1.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.1.0.0")]

static class Native
{
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint from, uint to, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int id, KeyBlock.Proc cb, IntPtr mod, uint tid);
    [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int n, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mods, uint vk);
    [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll")] public static extern uint SetThreadExecutionState(uint flags);
    [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
    [DllImport("user32.dll")] public static extern IntPtr RegisterPowerSettingNotification(IntPtr h, ref Guid setting, int flags);
    [DllImport("user32.dll")] public static extern bool UnregisterPowerSettingNotification(IntPtr handle);
    public delegate void WinEventProc(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] public static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc cb, uint pid, uint tid, uint flags);
    [DllImport("user32.dll")] public static extern bool UnhookWinEvent(IntPtr h);
    [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    [DllImport("user32.dll")] public static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
    [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint tid, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool LockWorkStation();
    [DllImport("kernel32.dll")] public static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("advapi32.dll")] public static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessageTimeout(IntPtr window, uint message, UIntPtr wParam, IntPtr lParam, uint flags, uint timeout, out UIntPtr result);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, int[] data, uint ini);
    public static readonly Guid LidSwitchState = new Guid("BA3E0F4D-B817-4094-A2D1-D56379E6A0F3");
    public static readonly Guid ConsoleDisplayState = new Guid("6FE69556-704A-47A0-8F24-C28D936FDA47");
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);
    public const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1;
    public const uint MOD_ALT = 0x1, MOD_CONTROL = 0x2, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000;
    public const int WM_HOTKEY = 0x312;
    public static readonly IntPtr HWND_BROADCAST = (IntPtr)0xffff, HWND_TOPMOST = (IntPtr)(-1);
    public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOACTIVATE = 0x10;
    public static readonly uint MyPid = (uint)Process.GetCurrentProcess().Id;

    // true when this process cannot look inside another one: an administrator window such as
    // Task Manager. Windows keeps those out of reach, so LidGuard can neither cover nor close them.
    public static bool IsOutOfReach(uint pid)
    {
        IntPtr p = OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
        if (p == IntPtr.Zero) return true;
        IntPtr token;
        bool ok = OpenProcessToken(p, 0x8, out token);   // TOKEN_QUERY
        if (ok) CloseHandle(token);
        CloseHandle(p);
        return !ok;
    }

    public static string ForegroundProcess()
    {
        uint pid;
        GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        try { using (var p = Process.GetProcessById((int)pid)) return p.ProcessName; } catch { return ""; }
    }

    public static bool OwnsForeground()
    {
        uint pid;
        GetWindowThreadProcessId(GetForegroundWindow(), out pid);
        return pid == MyPid;
    }

    // Windows refuses SetForegroundWindow from background apps; sharing input state
    // with the current foreground thread for a moment lets the cover take focus.
    public static void ForceForeground(IntPtr h)
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == h) return;
        uint pid;
        uint fgThread = GetWindowThreadProcessId(fg, out pid);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        BringWindowToTop(h);
        SetForegroundWindow(h);
        if (attached) AttachThreadInput(me, fgThread, false);
    }
}

static class Program
{
    [STAThread]
    static void Main(string[] args)
    {
        // watchdog: a helper process that locks Windows if LidGuard dies while the screen is locked
        int workWd = Array.IndexOf(args, "--work-watchdog");
        if (workWd >= 0 && workWd + 1 < args.Length) { SecureWorkSession.Watch(int.Parse(args[workWd + 1])); return; }
        int wd = Array.IndexOf(args, "--watchdog");
        if (wd >= 0 && wd + 1 < args.Length) { Guard.Watch(int.Parse(args[wd + 1])); return; }
        // --lock, --status, --awake-while, --agent-signal ...: short commands that never start the tray app
        int? command = Cli.Run(args);
        if (command.HasValue) { Environment.ExitCode = command.Value; return; }
        bool recover = Array.IndexOf(args, "--recover") >= 0;
        bool background = Array.IndexOf(args, "--background") >= 0;
        bool first;
        using (var mutex = new Mutex(true, "LidGuard.SingleInstance", out first))
        {
            if (!first)
            {
                if (recover) { Environment.ExitCode = 2; return; }
                // already running: ask that instance to show its window
                if (!background) Native.PostMessage(Native.HWND_BROADCAST, App.ShowMsg, IntPtr.Zero, IntPtr.Zero);
                return;
            }
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Power.RecoverIfStale();
            Guard.Release();
            EnergySaver.Exit();   // a power mode left behind by a crash
            if (recover)
            {
                Environment.ExitCode = RecoveryPending() ? 1 : 0;
                return;
            }
            // a previous run died while locked: put the taskbar and the rest back
            AppDomain.CurrentDomain.ProcessExit += (s, e) => { Power.RestoreNow(); Guard.Release(); EnergySaver.Exit(); };
            SystemEvents.SessionEnding += (s, e) => { Power.RestoreNow(); Guard.Release(); EnergySaver.Exit(); };
            // unexpected errors are written to crash.log, so a failure can be looked at afterwards
            Application.ThreadException += (s, e) => CrashLog.Write("window thread", e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) => CrashLog.Write("background", e.ExceptionObject as Exception ?? new Exception(String.Concat(e.ExceptionObject)));
            Application.Run(new App(background));
        }
    }
    static bool RecoveryPending()
    {
        return File.Exists(Path.Combine(Config.Dir, "restore.txt")) || Guard.Engaged || File.Exists(Path.Combine(Config.Dir, "dnd.flag")) || EnergySaver.Active;
    }
}

// Writes unexpected errors to %APPDATA%\LidGuard\crash.log. Local only; nothing is sent anywhere.
static class CrashLog
{
    static readonly object gate = new object();

    public static void Write(string where, Exception ex)
    {
        try
        {
            lock (gate)
            {
                Directory.CreateDirectory(Config.Dir);
                File.AppendAllText(Path.Combine(Config.Dir, "crash.log"),
                    DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + where + Environment.NewLine + ex + Environment.NewLine + Environment.NewLine);
            }
        }
        catch { }   // logging must never be the thing that fails
    }
}

// ---------- settings + password + secret key ----------
static class Config
{
    // LIDGUARD_HOME overrides the data folder (portable use, testing)
    public static readonly string Dir = Environment.GetEnvironmentVariable("LIDGUARD_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LidGuard");
    static readonly string FilePath = Path.Combine(Dir, "config.txt");
    static string salt = "", hash = "", keySalt = "", keyHash = "";
    public static bool Dark = true;
    public static string Hotkey = "Ctrl+L";

    // lock screen personalisation
    public static string Name = "", Note = "Back soon", City = "", Video = "", VideoSections = "", Wallpaper = "", VideoLoop = "", VideoLoopKey = "";   // VideoLoop: the baked seamless clip   // Wallpaper: "builtin" or "video"
    public static string WallStyle = "Classic";   // which built-in wallpaper: see Wallpaper.Styles
    public static string VideoLib = "";           // saved wallpaper videos: see VideoLibrary
    // "privacy": work sessions lock Windows (for privacy). "casual": work sessions only keep the PC awake.
    public static string Mode = "privacy";
    public static bool CasualMode { get { return Mode == "casual"; } }
    public static string WallpaperMode { get { return Wallpaper.Length > 0 ? Wallpaper : Video.Length > 0 ? "video" : "builtin"; } }
      // VideoSections: "3.4-7.01;15.2-16.41" plays just those parts, in order
    public static double Lat, Lon, VideoStart, VideoEnd, VideoSpeed = 1;   // loop only this part of the video (seconds; end 0 = to the end)

    static Config()
    {
        // Location stays unset until the user chooses a weather city.
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        try
        {
            foreach (var line in File.ReadAllLines(FilePath))
            {
                int i = line.IndexOf('=');
                if (i < 0) continue;
                string k = line.Substring(0, i), v = line.Substring(i + 1);
                if (k == "salt") salt = v; else if (k == "hash") hash = v; else if (k == "dark") Dark = v == "1";
                else if (k == "ksalt") keySalt = v; else if (k == "khash") keyHash = v;
                else if (k == "hotkey") Hotkey = v;
                else if (k == "name") Name = v; else if (k == "note") Note = v; else if (k == "city") City = v; else if (k == "video") Video = v; else if (k == "videosections") VideoSections = v; else if (k == "wallpaper") Wallpaper = v == "journey" ? "builtin" : v; else if (k == "wallstyle") WallStyle = v; else if (k == "mode") Mode = v == "casual" ? "casual" : "privacy"; else if (k == "videoloop") VideoLoop = v; else if (k == "videoloopkey") VideoLoopKey = v; else if (k == "videos") VideoLib = v;
                else if (k == "lat") double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out Lat);
                else if (k == "lon") double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out Lon);
                else if (k == "videostart") double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out VideoStart);
                else if (k == "videoend") double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out VideoEnd);
                else if (k == "videospeed") { double.TryParse(v, System.Globalization.NumberStyles.Float, inv, out VideoSpeed); if (VideoSpeed < 0.25 || VideoSpeed > 2) VideoSpeed = 1; }
                else extras[k] = v;
            }
        }
        catch { }
    }

    // settings added after 1.0 (alerts, automation, unlock methods) live here by name; unknown
    // names are kept as they are, so an older or newer LidGuard never drops another's settings
    static readonly Dictionary<string, string> extras = new Dictionary<string, string>();
    public static string Get(string key, string fallback = "") { string v; lock (extras) return extras.TryGetValue(key, out v) ? v : fallback; }
    public static bool On(string key, bool fallback = false) { string v = Get(key, null); return v == null ? fallback : v == "1"; }
    public static void Set(string key, string value) { lock (extras) extras[key] = value ?? ""; Save(); }
    public static void Set(string key, bool value) { Set(key, value ? "1" : "0"); }

    // a salted hash of a secret that is not typed, such as the token on a USB key
    public static string Seal(string secret) { string s, h; Store(secret, out s, out h); return s + ":" + h; }
    public static bool Matches(string secret, string sealedValue)
    {
        int i = sealedValue.IndexOf(':');
        return i > 0 && Check(secret, sealedValue.Substring(0, i), sealedValue.Substring(i + 1));
    }

    public static bool HasPassword { get { return hash.Length > 0; } }
    public static bool HasKey { get { return keyHash.Length > 0; } }
    public static bool HasPlace { get { return City.Length > 0 && (Lat != 0 || Lon != 0); } }

    static readonly object saveGate = new object();

    public static void Save()
    {
        lock (saveGate) SaveNow();
    }

    static void SaveNow()
    {
        var inv = System.Globalization.CultureInfo.InvariantCulture;
        Directory.CreateDirectory(Dir);
        var lines = new List<string> { "salt=" + salt, "hash=" + hash, "dark=" + (Dark ? "1" : "0"), "ksalt=" + keySalt, "khash=" + keyHash, "hotkey=" + Hotkey,
            "name=" + Name, "note=" + Note, "city=" + City, "lat=" + Lat.ToString(inv), "lon=" + Lon.ToString(inv), "video=" + Video, "videostart=" + VideoStart.ToString(inv), "videoend=" + VideoEnd.ToString(inv), "videosections=" + VideoSections, "videospeed=" + VideoSpeed.ToString(inv), "wallpaper=" + Wallpaper, "wallstyle=" + WallStyle, "mode=" + Mode, "videoloop=" + VideoLoop, "videoloopkey=" + VideoLoopKey, "videos=" + VideoLib };
        lock (extras) foreach (var pair in extras) lines.Add(pair.Key + "=" + pair.Value);
        File.WriteAllLines(FilePath, lines);
    }

    static byte[] Derive(string input, byte[] s)
    {
        using (var d = new Rfc2898DeriveBytes(input, s, 100000)) return d.GetBytes(32);
    }

    static void Store(string input, out string s64, out string h64)
    {
        var s = new byte[16];
        using (var rng = RandomNumberGenerator.Create()) rng.GetBytes(s);
        s64 = Convert.ToBase64String(s);
        h64 = Convert.ToBase64String(Derive(input, s));
    }

    static bool Check(string input, string s, string h)
    {
        // a damaged settings file refuses every password instead of failing on the cover
        byte[] expected, actual;
        try
        {
            expected = Convert.FromBase64String(h);
            if (expected.Length != 32) return false;
            actual = Derive(input, Convert.FromBase64String(s));
        }
        catch (FormatException) { return false; }
        catch (ArgumentException) { return false; }   // the salt is too short
        int diff = 0;
        for (int i = 0; i < expected.Length; i++) diff |= expected[i] ^ actual[i];
        return diff == 0;
    }

    public static void SetPassword(string pw) { Store(pw, out salt, out hash); Save(); }
    public static bool Verify(string pw) { return Check(pw, salt, hash); }

    // the user picks their own key; only a salted hash is stored (case-sensitive)
    public static void SetKey(string key) { Store(key, out keySalt, out keyHash); Save(); }
    public static bool VerifyKey(string key) { return Check(key, keySalt, keyHash); }
}

// keeps the baked seamless loop of the chosen video in step with the settings
static class Loop
{
    static int building;

    static string CurrentKey()
    {
        return Config.Video.Length > 0 ? LoopBuilder.Key(Config.Video, Config.VideoSections, Config.VideoSpeed) : "";
    }

    public static bool Ready
    {
        get
        {
            return Config.VideoLoop.Length > 0 && System.IO.File.Exists(Config.VideoLoop)
                && Config.VideoLoopKey.Length > 0 && Config.VideoLoopKey == CurrentKey();
        }
    }

    // (re)build in the background when the video, its sections or the speed changed
    public static void EnsureAsync()
    {
        if (Config.WallpaperMode != "video" || Config.Video.Length == 0 || !System.IO.File.Exists(Config.Video)) return;
        if (VideoWallpaper.ParseSections(Config.VideoSections).Count == 0 && Config.VideoSpeed == 1) return;   // nothing to bake
        if (Ready || Interlocked.Exchange(ref building, 1) == 1) return;
        string key = CurrentKey(), video = Config.Video, sections = Config.VideoSections;
        double speed = Config.VideoSpeed;
        var parts = VideoWallpaper.ParseSections(sections);
        if (parts.Count == 0) parts.Add(new[] { Config.VideoStart, Config.VideoEnd });
        var thread = new Thread(() =>
        {
            try
            {
                // each video has its own loop file, so switching between saved videos never rebuilds one
                string dest = Path.Combine(Config.Dir, Path.GetFileNameWithoutExtension(video) + "-loop.mp4"), temp = dest + ".building.mp4";
                LoopBuilder.Build(video, parts, speed, temp);
                if (File.Exists(dest)) File.Delete(dest);
                File.Move(temp, dest);
                lock (typeof(Config)) VideoLibrary.SetLoop(video, dest, key);
            }
            catch { }
            finally { building = 0; }
        }) { IsBackground = true, Name = "LidGuard loop builder", Priority = ThreadPriority.BelowNormal };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }
}

// Saved wallpaper videos. Each keeps its own file, trim (sections), speed and baked loop, so switching
// between them never loses a video's settings. Stored in the config as one line; the separators are
// control characters because sections use ';' and loop keys use '|'.
static class VideoLibrary
{
    internal sealed class Entry
    {
        public string Name = "", Path = "", Sections = "", LoopPath = "", LoopKey = "";
        public double Speed = 1;
    }

    const char RecordSep = '\u001e', FieldSep = '\u001f';
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    static List<Entry> Parse()
    {
        var list = new List<Entry>();
        foreach (var rec in Config.VideoLib.Split(RecordSep))
        {
            var f = rec.Split(FieldSep);
            if (f.Length < 6 || f[1].Length == 0) continue;
            double speed;
            if (!double.TryParse(f[3], System.Globalization.NumberStyles.Float, Inv, out speed)) speed = 1;
            list.Add(new Entry { Name = f[0], Path = f[1], Sections = f[2], Speed = speed, LoopPath = f[4], LoopKey = f[5] });
        }
        return list;
    }

    static void Store(List<Entry> list)
    {
        var recs = new List<string>();
        foreach (var e in list)
            recs.Add(string.Join(FieldSep.ToString(), new[] { e.Name, e.Path, e.Sections, e.Speed.ToString(Inv), e.LoopPath, e.LoopKey }));
        Config.VideoLib = string.Join(RecordSep.ToString(), recs);
    }

    static Entry Find(List<Entry> list, string path)
    {
        foreach (var e in list) if (string.Equals(e.Path, path, StringComparison.OrdinalIgnoreCase)) return e;
        return null;
    }

    // the saved videos whose files still exist, with the current video always among them
    public static List<Entry> All()
    {
        Remember();
        var list = Parse();
        list.RemoveAll(e => !File.Exists(e.Path));
        return list;
    }

    public static string CurrentName()
    {
        var e = Find(Parse(), Config.Video);
        return e != null ? e.Name : "Video";
    }

    // copies the current video's settings into the library (a video chosen before the library existed is added)
    public static void Remember()
    {
        if (Config.Video.Length == 0) return;
        var list = Parse();
        var e = Find(list, Config.Video);
        if (e == null)
        {
            string name = System.IO.Path.GetFileNameWithoutExtension(Config.Video);
            list.Add(e = new Entry { Name = name == "wallpaper" ? "My video" : name, Path = Config.Video });
        }
        e.Sections = Config.VideoSections;
        e.Speed = Config.VideoSpeed;
        e.LoopPath = Config.VideoLoop;
        e.LoopKey = Config.VideoLoopKey;
        Store(list);
    }

    public static void Use(Entry e)
    {
        Remember();
        Config.Video = e.Path;
        Config.VideoSections = e.Sections;
        Config.VideoSpeed = e.Speed;
        Config.VideoStart = Config.VideoEnd = 0;
        Config.VideoLoop = e.LoopPath;
        Config.VideoLoopKey = e.LoopKey;
        Config.Wallpaper = "video";
        Config.Save();
        Loop.EnsureAsync();
    }

    public static void Add(string name, string path)
    {
        Remember();
        var list = Parse();
        var e = Find(list, path);
        if (e == null) list.Add(e = new Entry { Path = path });
        e.Name = name;
        e.Sections = ""; e.Speed = 1; e.LoopPath = ""; e.LoopKey = "";
        Store(list);
        Use(e);
    }

    public static void Rename(string path, string name)
    {
        var list = Parse();
        var e = Find(list, path);
        if (e == null) return;
        e.Name = name;
        Store(list);
        Config.Save();
    }

    // a finished loop build: stored with its video, and made current if that video is still the one in use
    public static void SetLoop(string video, string loopPath, string key)
    {
        if (string.Equals(Config.Video, video, StringComparison.OrdinalIgnoreCase)) { Config.VideoLoop = loopPath; Config.VideoLoopKey = key; }
        var list = Parse();
        var e = Find(list, video);
        if (e != null) { e.LoopPath = loopPath; e.LoopKey = key; Store(list); }
        Config.Save();
    }
}

static class Hotkeys
{
    public static readonly string[] Names = { "Ctrl+L", "Ctrl+Alt+L", "Ctrl+Shift+L", "Off" };
    public const uint KeyL = 0x4C;

    public static bool Modifiers(string name, out uint mods)
    {
        mods = 0;
        if (name == "Ctrl+L") mods = Native.MOD_CONTROL;
        else if (name == "Ctrl+Alt+L") mods = Native.MOD_CONTROL | Native.MOD_ALT;
        else if (name == "Ctrl+Shift+L") mods = Native.MOD_CONTROL | Native.MOD_SHIFT;
        return mods != 0;
    }
}

static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static bool Enabled
    {
        get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue("LidGuard") != null; }
    }

    public static void Set(bool on)
    {
        using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue("LidGuard", "\"" + Application.ExecutablePath + "\" --background");
            else k.DeleteValue("LidGuard", false);
        }
    }
}

static class AppIcon
{
    static Icon Load(Size? size)
    {
        var st = typeof(AppIcon).Assembly.GetManifestResourceStream("LidGuard.ico");
        if (st == null) return SystemIcons.Shield;
        using (st) return size.HasValue ? new Icon(st, size.Value) : new Icon(st);
    }

    public static Icon Full { get { return Load(null); } }
    public static Icon Small { get { return Load(SystemInformation.SmallIconSize); } }
}

// ---------- power: keep running with the lid closed, restore afterwards ----------
static class Power
{
    static readonly string StateFile = Path.Combine(Config.Dir, "restore.txt");
    static readonly object gate = new object(), run = new object();
    static System.Threading.Tasks.Task queue = System.Threading.Tasks.Task.FromResult(0);

    // power changes run in order on a worker thread so the UI (and the keyboard hook) never stalls
    // lid setting first: closing the lid right after locking must already be safe
    public static void EnterWorkModeAsync()
    {
        lock (gate) queue = queue.ContinueWith(t =>
        {
            try { EnterWorkMode(); Dnd.On(); }
            catch (Exception ex)
            {
                MessageBox.Show("Could not enable closed-lid work mode. Your laptop may still sleep when closed.\n" + ex.Message,
                    "LidGuard power settings", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        });
    }
    public static void RestoreAsync() { lock (gate) queue = queue.ContinueWith(t => Restore()); }

    // finish anything queued, then make sure the user's settings are back (exit, sign-out)
    public static void RestoreNow()
    {
        try { queue.Wait(5000); } catch { }
        Restore();
    }

    internal static bool HasPending { get { return File.Exists(StateFile); } }
    internal static void EnterSecureWorkMode()
    {
        lock (run) PowerRecovery.Enter(StateFile, Backend);
    }

    internal static IPowerBackend Backend = new WindowsPowerBackend();
    static void EnterWorkMode()
    {
        lock (run) PowerRecovery.Enter(StateFile, Backend);
    }

    static void Restore()
    {
        Dnd.Off();
        lock (run)
        {
            try { PowerRecovery.Restore(StateFile, Backend); }
            catch (Exception ex) { Trace.TraceError("Power restore failed: " + ex.Message); }
        }
    }

    // if a previous run died while locked, put the user's power settings back
    public static void RecoverIfStale() { RestoreNow(); }
}

// ---------- Do Not Disturb while locked (Windows presentation mode silences notifications) ----------
static class Dnd
{
    // the flag lets a later run turn it back off if LidGuard died while locked
    static readonly string Flag = Path.Combine(Config.Dir, "dnd.flag");
    internal static bool HasPending { get { return File.Exists(Flag); } }

    static bool Run(string arg)
    {
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PresentationSettings.exe"), arg) { UseShellExecute = false, CreateNoWindow = true };
            // PresentationSettings may stay running; don't wait on it
            using (var process = Process.Start(psi)) return process != null;
        }
        catch { return false; }
    }

    public static void On()
    {
        Directory.CreateDirectory(Config.Dir);
        File.WriteAllText(Flag, "1");
        Run("/start");
    }

    public static void Off()
    {
        if (!File.Exists(Flag)) return;
        if (!Run("/stop")) return;
        try { File.Delete(Flag); } catch { }
    }
}

// ---------- block app-switching shortcuts while locked ----------
static class KeyBlock
{
    public delegate IntPtr Proc(int n, IntPtr w, IntPtr l);
    static readonly Proc proc = Callback;   // keep a reference so it is not collected
    static IntPtr hook = IntPtr.Zero;
    static Thread thread;
    static uint threadId;
    // the blocked Win keys never reach Windows, so whether one is held is tracked here. A held key
    // repeats about 30 times a second, so the state lapses on its own if a release is ever missed
    // and can never leave the password box deaf.
    static int winHeldUntil;
    public static volatile bool AllowCredentialUi;

    [StructLayout(LayoutKind.Sequential)]
    struct KBD { public uint vk, scan, flags, time; public IntPtr extra; }

    // the hook lives on its own thread: Windows silently drops a keyboard hook that answers
    // too slowly, and the UI thread is busy painting the video
    public static void Install()
    {
        if (thread != null) return;
        var ready = new ManualResetEvent(false);
        thread = new Thread(() =>
        {
            threadId = Native.GetCurrentThreadId();
            hook = Native.SetWindowsHookEx(13, proc, Native.GetModuleHandle(Process.GetCurrentProcess().MainModule.ModuleName), 0);
            ready.Set();
            Native.MSG m;
            while (Native.GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
            Native.UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
        }) { IsBackground = true, Name = "LidGuard keyboard guard", Priority = ThreadPriority.Highest };
        thread.Start();
        ready.WaitOne(2000);
    }

    public static void Remove()
    {
        if (thread == null) return;
        Native.PostThreadMessage(threadId, 0x12, IntPtr.Zero, IntPtr.Zero);   // WM_QUIT
        thread.Join(2000);
        thread = null;
    }

    static IntPtr Callback(int n, IntPtr w, IntPtr l)
    {
        if (n >= 0)
        {
            var k = (KBD)Marshal.PtrToStructure(l, typeof(KBD));
            uint vk = k.vk;
            if (vk == 0x5B || vk == 0x5C) winHeldUntil = (k.flags & 0x80) != 0 ? 0 : Environment.TickCount + 1000;
            // keys only ever go to the cover; anything aimed at a window behind it is dropped. The one
            // exception is Windows' own Hello prompt while the cover asked for it (for a PIN)
            if (!Native.OwnsForeground() && !(AllowCredentialUi && Native.ForegroundProcess() == "CredentialUIBroker")) return (IntPtr)1;
            bool alt = (k.flags & 0x20) != 0;
            bool ctrl = (Native.GetAsyncKeyState(0x11) & 0x8000) != 0;
            if (vk == 0x5B || vk == 0x5C || vk == 0x5D) return (IntPtr)1;            // Win keys, Menu key
            // nothing typed while a Win key is held gets through: Xbox Game Bar still reacts to Win+G
            // when only the Win key is dropped, and its overlay sits above every other window
            if (winHeldUntil != 0 && Environment.TickCount - winHeldUntil < 0) return (IntPtr)1;
            if (alt && (vk == 0x09 || vk == 0x1B || vk == 0x73)) return (IntPtr)1;     // Alt+Tab, Alt+Esc, Alt+F4
            if (ctrl && vk == 0x1B) return (IntPtr)1;                                  // Ctrl+Esc, Ctrl+Shift+Esc
            if (vk == 0x2C) return (IntPtr)1;                                          // Print Screen (opens the Snipping Tool)
            if ((vk >= 0xA6 && vk <= 0xAC) || (vk >= 0xB4 && vk <= 0xB7)) return (IntPtr)1;   // browser, mail, media-player and app keys
        }
        return Native.CallNextHookEx(hook, n, w, l);
    }
}

// ---------- guardrails while locked: everything outside the cover stays out of reach ----------
// hides the taskbar, turns off Task Manager (the one useful item behind Ctrl+Alt+Del) and the
// Sticky/Filter/Toggle Keys shortcuts, whose pop-ups link into Settings. Everything is put back
// on unlock; guard.txt holds the originals so a later run or the watchdog can restore them.
static class Guard
{
    static readonly string StateFile = Path.Combine(Config.Dir, "guard.txt");
    const string PolicyKey = @"Software\Microsoft\Windows\CurrentVersion\Policies\System";
    static readonly object gate = new object();
    // SPI get/set pairs and struct sizes for STICKYKEYS, FILTERKEYS, TOGGLEKEYS; bit 0x4 is "shortcut active" in all three
    static readonly uint[][] Shortcuts = { new uint[] { 0x3A, 0x3B, 8 }, new uint[] { 0x32, 0x33, 24 }, new uint[] { 0x34, 0x35, 8 } };
    static Process watchdog;

    public static bool Engaged { get { return File.Exists(StateFile); } }

    public static void Engage()
    {
        lock (gate)
        {
            try
            {
                if (!File.Exists(StateFile))
                {
                    var saved = new List<string>();
                    using (var k = Registry.CurrentUser.OpenSubKey(PolicyKey))
                    {
                        object v = k == null ? null : k.GetValue("DisableTaskMgr");
                        saved.Add(v == null ? "" : v.ToString());
                    }
                    foreach (var s in Shortcuts) saved.Add(ShortcutFlags(s).ToString());
                    Directory.CreateDirectory(Config.Dir);
                    File.WriteAllText(StateFile, string.Join(",", saved));
                }
            }
            catch { }
            // the policy key is admin-only on most PCs; then Task Manager is handled by the focus guard instead
            try { using (var k = Registry.CurrentUser.CreateSubKey(PolicyKey)) k.SetValue("DisableTaskMgr", 1, RegistryValueKind.DWord); } catch { }
            foreach (var s in Shortcuts) { try { SetShortcutFlags(s, ShortcutFlags(s) & ~4); } catch { } }
            HideTaskbars();
        }
        StartWatchdog();
    }

    public static void Release()
    {
        StopWatchdog();
        lock (gate)
        {
            if (!File.Exists(StateFile)) return;
            ShowTaskbars();
            try
            {
                var p = File.ReadAllText(StateFile).Trim().Split(',');
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(PolicyKey, true))
                        if (k != null)
                        {
                            if (p[0].Length == 0) k.DeleteValue("DisableTaskMgr", false);
                            else k.SetValue("DisableTaskMgr", int.Parse(p[0]), RegistryValueKind.DWord);
                        }
                }
                catch { return; }
                for (int i = 0; i < Shortcuts.Length && i + 1 < p.Length; i++)
                    SetShortcutFlags(Shortcuts[i], (ShortcutFlags(Shortcuts[i]) & ~4) | (int.Parse(p[i + 1]) & 4));
                File.Delete(StateFile);
            }
            catch { }
        }
    }

    static int ShortcutFlags(uint[] s)
    {
        var data = new int[s[2] / 4];
        data[0] = (int)s[2];
        return Native.SystemParametersInfo(s[0], s[2], data, 0) ? data[1] : 0;
    }

    // not saved to the profile (last argument 0), so a restart brings the shortcuts back regardless
    static void SetShortcutFlags(uint[] s, int flags)
    {
        var data = new int[s[2] / 4];
        data[0] = (int)s[2];
        if (!Native.SystemParametersInfo(s[0], s[2], data, 0)) throw new InvalidOperationException("Could not read accessibility settings.");
        data[1] = flags;
        if (!Native.SystemParametersInfo(s[1], s[2], data, 0)) throw new InvalidOperationException("Could not restore accessibility settings.");
    }

    // the taskbar on every screen; Explorer can bring it back, so the lock re-hides it regularly
    public static void HideTaskbars() { Taskbars(0); }
    static void ShowTaskbars() { Taskbars(8); }   // SW_SHOWNA: show without taking focus

    static void Taskbars(int cmd)
    {
        foreach (var cls in new[] { "Shell_TrayWnd", "Shell_SecondaryTrayWnd" })
            for (IntPtr h = Native.FindWindowEx(IntPtr.Zero, IntPtr.Zero, cls, null); h != IntPtr.Zero; h = Native.FindWindowEx(IntPtr.Zero, h, cls, null))
                Native.ShowWindow(h, cmd);
    }

    // also called every tick while locked: a watchdog that was ended is started again, so it cannot
    // be removed first to make ending LidGuard itself go unnoticed
    public static void StartWatchdog()
    {
        try
        {
            if (watchdog != null && !watchdog.HasExited) return;
            watchdog = Process.Start(new ProcessStartInfo(Application.ExecutablePath, "--watchdog " + Native.MyPid) { UseShellExecute = false, CreateNoWindow = true });
        }
        catch { watchdog = null; }
    }

    static void StopWatchdog()
    {
        try { if (watchdog != null && !watchdog.HasExited) watchdog.Kill(); } catch { }
        watchdog = null;
    }

    // runs in the watchdog process: if LidGuard ends while still locked (crash, killed),
    // lock Windows itself so the desktop never sits open, then put the user's settings back
    public static void Watch(int pid)
    {
        try { using (var p = Process.GetProcessById(pid)) p.WaitForExit(); } catch { }
        if (!Engaged) return;
        Native.LockWorkStation();
        Power.RestoreNow();
        Release();
    }
}

// ---------- the tray app: owns the hotkey, the main window and the lock ----------
class App : ApplicationContext
{
    public static readonly uint ShowMsg = Native.RegisterWindowMessage("LidGuard.ShowWindow");
    readonly NotifyIcon tray;
    readonly MessageWindow msgWin;
    Form main;                  // MainForm (privacy) or CasualForm, by mode
    AgentWatch casualWatch;     // runs in casual mode, or for phone alerts: the agent list, the feed and the notices
    readonly AgentSignals.Reader signals = new AgentSignals.Reader();
    readonly Triggers triggers = new Triggers();
    readonly System.Windows.Forms.Timer automation = new System.Windows.Forms.Timer { Interval = HeatGuard.Interval };
    HeatGuard heat;
    bool heatStarting, windowsLocked;
    BluetoothWatch bluetooth;
    SettingsForm settingsForm;
    string updateUrl;
    Control anchor;             // UI thread anchor, for work that finishes on a background thread
    LockSession session;
    readonly SecureWorkSession work;
    public bool Quitting;
    public bool HotkeyOk = true;

    public App(bool background)
    {
        msgWin = new MessageWindow(this);
        work = new SecureWorkSession(SessionReport);
        work.AgentsFinished = () => anchor.BeginInvoke((Action)(() =>
        {
            if (PhoneAlerts.OnFinish) PhoneAlerts.Send("Agents finished", "No agent has been working for 10 minutes. " + (FinishAction.Current == "Nothing" ? "The session ended." : FinishAction.Current + " in 60 seconds."), "checkered_flag");
            FinishAction.Run(Balloon);
        }));
        var menu = MenuRenderer.NewMenu();
        var miLock = menu.Items.Add("Privacy cover", null, (a, e) => Lock());
        menu.Items.Add("Lock Windows securely", null, (a, e) => SecureLock());
        var miWork = menu.Items.Add("Secure closed-lid session...", null, (a, e) => StartWork());
        var miEndWork = menu.Items.Add("End work session", null, (a, e) => work.End("Session ended."));
        var miRecovery = menu.Items.Add("Retry recovery", null, (a, e) => RetryRecovery());
        var miRecoveryStatus = menu.Items.Add("", null);
        miRecoveryStatus.Enabled = false;
        var miOpen = menu.Items.Add("Open LidGuard", null, (a, e) => ShowMain());
        var miSettings = menu.Items.Add("Settings...", null, (a, e) => ShowSettings());
        menu.Items.Add(new ToolStripSeparator());
        var miExit = menu.Items.Add("Exit", null, (a, e) => Quit());
        menu.Opening += (a, e) =>
        {
            miLock.Enabled = session == null && !work.Active;
            miOpen.Enabled = miExit.Enabled = miSettings.Enabled = session == null;
            miWork.Enabled = session == null && !work.Active;
            miEndWork.Enabled = work.Active;
            miRecovery.Enabled = CanRetryRecovery;
            miRecoveryStatus.Text = RecoveryStatus;
            miEndWork.Text = "End session (" + work.Status + ")";
        };
        tray = new NotifyIcon { Icon = AppIcon.Small, Text = "LidGuard", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (a, e) => { if (e.Button == MouseButtons.Left) ShowMain(); };
        tray.BalloonTipClicked += (a, e) => { if (updateUrl != null) try { Process.Start(updateUrl); } catch { } };

        anchor = new Control();
        anchor.CreateControl();
        ApplySettings();
        ApplyHotkey(false);
        automation.Tick += (a, e) => Automate();
        automation.Start();
        bluetooth = new BluetoothWatch(() => anchor.BeginInvoke((Action)WalkedAway));
        SystemEvents.SessionSwitch += OnSessionSwitch;
        // have the wallpaper and weather ready before the first lock, so the cover appears instantly
        var size = Screen.PrimaryScreen.Bounds.Size;
        ThreadPool.QueueUserWorkItem(_ => { try { Wallpaper.Get(size); } catch { } });
        Loop.EnsureAsync();
        Weather.Refresh();
        if (!background || (!Config.HasPassword && !Config.CasualMode)) ShowMain();
    }

    public void Balloon(string text) { updateUrl = null; tray.ShowBalloonTip(3000, "LidGuard", text, ToolTipIcon.Info); }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason == SessionSwitchReason.SessionLock) windowsLocked = true;
        else if (e.Reason == SessionSwitchReason.SessionUnlock) windowsLocked = false;
    }

    // nobody is at the PC: the cover is up, a session keeps it awake, Windows is locked or the lid is
    // closed. Agent alerts only go to the phone then; at the PC the tray notices are enough.
    bool Away { get { return session != null || work.Active || windowsLocked || !msgWin.LidOpen; } }

    // a session ended or needs attention: the tray says why, and so does the phone, unless it ended
    // because someone stopped it, came back, or the agents finished (that alert is sent separately)
    static readonly string[] Expected = { "Session ended.", "Stopped.", "Replaced by a new session.", "Windows sign-in ended", "No agent has been working" };
    void SessionReport(string text)
    {
        Balloon(text);
        foreach (var start in Expected) if (text.StartsWith(start)) return;
        if (PhoneAlerts.OnPower) PhoneAlerts.Send("LidGuard session", text, "zzz");
    }

    // settings that decide what runs in the background
    public void ApplySettings()
    {
        if (Config.CasualMode || PhoneAlerts.Enabled || Triggers.OnAgent) StartCasualWatch(); else StopCasualWatch();
    }

    public void ShowSettings(string page = null)
    {
        if (session != null) return;
        if (settingsForm == null || settingsForm.IsDisposed)
        {
            settingsForm = new SettingsForm(this, page);
            settingsForm.FormClosed += (a, e) => settingsForm = null;
        }
        settingsForm.Show();
        settingsForm.Activate();
    }

    // agents connected through hooks or Codex's notify program report here
    public void ReadSignals()
    {
        var found = signals.ReadNew();
        if (casualWatch == null) return;
        foreach (var sig in found) casualWatch.Apply(sig);
    }

    // every few seconds: start on a trigger, energy saver, heat, update check
    void Automate()
    {
        ReadSignals();   // in case a broadcast was missed
        string fired = triggers.Check();
        if (fired != null && Config.CasualMode && session == null && !work.Active)
        {
            StartCasual(1440, fired != "charger", fired == "charger");
            Balloon(fired == "charger" ? "Charger connected: keeping the PC awake until it comes out." : "Monitor connected: keeping the PC awake while agents work.");
        }

        bool active = work.Active || session != null;
        bool onBattery = SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Offline;
        if (active && onBattery && EnergySaver.Enabled) EnergySaver.Enter(); else EnergySaver.Exit();

        if (active && HeatGuard.Enabled)
        {
            // performance counters can take a few seconds to open: never on the window thread
            if (heat == null && !heatStarting)
            {
                heatStarting = true;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    var made = new HeatGuard();
                    try { anchor.BeginInvoke((Action)(() => { heatStarting = false; if (heat == null) heat = made; else made.Dispose(); })); }
                    catch (InvalidOperationException) { made.Dispose(); }
                });
            }
            else if (heat != null)
            {
                string hot = heat.Sample();
                if (hot != null) TooWarm(hot);
                else
                {
                    string drain = heat.Drain();
                    if (drain != null && PhoneAlerts.OnPower) PhoneAlerts.Send("Battery draining fast", drain, "battery");
                }
            }
        }
        else if (heat != null) { heat.Dispose(); heat = null; }

        if (Updates.Due) CheckForUpdate();
    }

    // stops at the first sign of heat: the session ends, and with nobody at the PC (lid closed, cover up
    // or Windows locked) it sleeps too. A cover stays up through sleep.
    void TooWarm(string reason)
    {
        heat.Dispose();
        heat = null;
        bool sleep = session != null || windowsLocked || !msgWin.LidOpen;
        if (PhoneAlerts.OnPower) PhoneAlerts.Send("LidGuard: PC running hot", reason + (sleep ? " Putting it to sleep." : " The session ended."), "fire", true);
        if (work.Active) work.End("The PC got too warm. " + reason);
        if (!sleep) return;
        Balloon("The PC got too warm. Sleeping in 10 seconds.");
        var t = new System.Windows.Forms.Timer { Interval = 10000 };
        t.Tick += (a, e) => { t.Dispose(); try { Application.SetSuspendState(PowerState.Suspend, false, false); } catch { } };
        t.Start();
    }

    void CheckForUpdate()
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Updates.Release found = null;
            try { found = Updates.Newer(); } catch { }
            if (found == null) return;
            try
            {
                anchor.BeginInvoke((Action)(() =>
                {
                    tray.ShowBalloonTip(8000, "LidGuard " + found.Version.ToString(3) + " is out", "Click to open the release page.", ToolTipIcon.Info);
                    updateUrl = found.Url;
                }));
            }
            catch (InvalidOperationException) { }
        });
    }

    // the chosen Bluetooth device left: put up the cover (privacy mode, and only when it can lock straight away)
    void WalkedAway()
    {
        if (Config.CasualMode || session != null || work.Active || !Config.HasPassword || !File.Exists(NoticeFile)) return;
        foreach (Form f in Application.OpenForms) if (f.Modal) return;
        Lock();
        if (session != null) AttemptLog.Record("Cover put up: " + Config.Get("bt.name") + " walked away");
    }

    public bool ApplyHotkey(bool interactive)
    {
        msgWin.ClearHotkey();
        uint mods;
        HotkeyOk = true;
        if (!Hotkeys.Modifiers(Config.Hotkey, out mods)) { tray.Text = "LidGuard"; return true; }
        if (msgWin.SetHotkey(mods, Hotkeys.KeyL)) { tray.Text = "LidGuard - " + Config.Hotkey + " to lock"; return true; }
        HotkeyOk = false;
        tray.Text = "LidGuard";
        string msg = Config.Hotkey + " is already taken by another app. Pick a different shortcut in LidGuard.";
        if (interactive) MessageBox.Show(msg, "LidGuard", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        else Balloon(msg);
        return false;
    }

    public bool CanRetryRecovery { get { return session == null && !work.Active && (Power.HasPending || Guard.Engaged || Dnd.HasPending); } }
    public string RecoveryStatus
    {
        get
        {
            if (session != null || work.Active) return "Settings will restore when the session ends";
            var pending = new List<string>();
            if (Power.HasPending) pending.Add("power");
            if (Guard.Engaged) pending.Add("desktop controls");
            if (Dnd.HasPending) pending.Add("notifications");
            return pending.Count == 0 ? "No recovery needed" : "Recovery needed: " + string.Join(", ", pending);
        }
    }
    public void RetryRecovery()
    {
        if (!CanRetryRecovery) return;
        try
        {
            work.RetryRecovery();
            Guard.Release();
            Dnd.Off();
            Balloon(CanRetryRecovery ? "Recovery is incomplete. Saved recovery files are preserved; see README for manual recovery." : "Recovery complete. Settings restored.");
        }
        catch (Exception ex) { Balloon("Recovery could not finish: " + ex.Message); }
    }

    public bool WorkActive { get { return work.Active; } }
    public string WorkStatus { get { return work.Status; } }
    public double WorkRemaining { get { return work.Remaining; } }
    public void StartWork()
    {
        if (session != null) return;
        if (work.Active) { work.End("Session ended."); return; }
        foreach (Form f in Application.OpenForms) if (f.Modal) { f.Activate(); return; }
        using (var dialog = new WorkSessionDialog(!Config.CasualMode))
        {
            if (dialog.ShowDialog(main) != DialogResult.OK) return;
            try { work.Start(dialog.Options); }
            catch (Exception ex) { MessageBox.Show(ex.Message, "Could not start session", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }
    }

    public void SecureLock()
    {
        if (!Native.LockWorkStation())
            Balloon("Windows could not lock this session. Try Win+L.");
    }

    // casual mode: a session that keeps the PC awake and never locks. The quiet option ends it after 10 minutes with no agent working.
    public void StartCasual(int minutes, bool endWhenQuiet, bool pluggedInOnly = false)
    {
        if (session != null) return;
        try
        {
            if (work.Active) work.End("Replaced by a new session.");
            work.Start(new WorkPolicy(minutes, pluggedInOnly, 20, false, false, endWhenQuiet ? 10 : 0));
        }
        catch (Exception ex) { Balloon(ex.Message); }
    }

    public void StopCasual()
    {
        if (work.Active) work.End("Stopped.");
    }

    public List<AgentWatch.Status> AgentStatuses()
    {
        return casualWatch == null ? new List<AgentWatch.Status>() : casualWatch.Snapshot();
    }

    public List<AgentWatch.Event> AgentEvents()
    {
        return casualWatch == null ? new List<AgentWatch.Event>() : casualWatch.Events();
    }

    // casual mode keeps watching agents, so the feed and the notices are there even with the window closed
    void StartCasualWatch()
    {
        if (casualWatch != null) return;
        casualWatch = new AgentWatch();
        casualWatch.OnEvent = e =>
        {
            try { anchor.BeginInvoke((Action)(() => Announce(e))); }
            catch (InvalidOperationException) { }   // shutting down
        };
    }

    void StopCasualWatch()
    {
        if (casualWatch == null) return;
        casualWatch.Dispose();
        casualWatch = null;
    }

    void Announce(AgentWatch.Event e)
    {
        string done = e.Worked > TimeSpan.FromSeconds(30) ? e.Name + " finished after " + Math.Max(1, (int)Math.Round(e.Worked.TotalMinutes)) + " min" : e.Name + " finished its turn";
        if (Away && e.NeedsInput && PhoneAlerts.OnInput) PhoneAlerts.Send(e.Name + " needs you", "It is waiting for an answer or a permission (" + e.Time.ToString("HH:mm") + ").", "raising_hand", true);
        else if (Away && !e.Started && !e.NeedsInput && PhoneAlerts.OnFinish) PhoneAlerts.Send(done, "Finished at " + e.Time.ToString("HH:mm") + ".", "white_check_mark");
        // an agent starting can start a keep-awake session on its own (casual mode)
        if (e.Started && Triggers.OnAgent && Config.CasualMode && session == null && !work.Active)
        {
            StartCasual(1440, true);
            Balloon(e.Name + " started working: keeping the PC awake until agents finish.");
            return;
        }
        if (!Config.CasualMode) return;
        if (e.NeedsInput) Balloon(e.Name + " needs your input");
        else if (e.Started) Balloon(e.Name + " started working");
        else Balloon(done);
    }

    // switches between casual and privacy. The window is rebuilt for the new mode after the control that asked has finished.
    public void SetMode(string mode)
    {
        Config.Mode = mode == "casual" ? "casual" : "privacy";
        Config.Save();
        ApplySettings();
        if (main == null || main.IsDisposed) return;
        bool wasVisible = main.Visible;
        main.BeginInvoke((Action)(() =>
        {
            if (main == null) return;
            main.Hide();
            main.Dispose();
            main = null;
            if (wasVisible) ShowMain();
        }));
    }

    static readonly string NoticeFile = Path.Combine(Config.Dir, "notice-seen.txt");

    // a plain MessageBox from a tray app can open behind other windows, so the notice gets a topmost owner
    static bool ConfirmNotice()
    {
        DialogResult answer;
        using (var owner = new Form { TopMost = true, ShowInTaskbar = false, Opacity = 0, Size = new Size(1, 1), StartPosition = FormStartPosition.CenterScreen })
        {
            owner.Show();
            owner.Activate();
            answer = MessageBox.Show(owner, "Privacy cover hides the desktop but is not a Windows security lock. " +
                "Use the tray's Lock Windows securely command when you need Windows authentication.\n\nStart the privacy cover?",
                "Privacy cover", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        }
        if (answer != DialogResult.OK) return false;
        Directory.CreateDirectory(Config.Dir);
        File.WriteAllText(NoticeFile, "1");
        return true;
    }

    public void Lock()
    {
        // casual mode has no lock and no password: the shortcut just brings the window forward
        if (Config.CasualMode) { ShowMain(); return; }
        if (session != null || work.Active) return;
        // a dialog (e.g. change password) is open: bring it forward instead of locking over it
        foreach (Form f in Application.OpenForms) if (f.Modal) { f.Activate(); return; }
        if (!Config.HasPassword)
        {
            using (var password = new PasswordDialog(false)) password.ShowDialog(main);
            if (!Config.HasPassword) return;
        }
        // the notice is shown once; after that the shortcut locks straight away
        if (!File.Exists(NoticeFile) && !ConfirmNotice()) return;
        bool mainWasVisible = main != null && main.Visible;
        if (main != null) main.Hide();
        if (settingsForm != null && !settingsForm.IsDisposed) settingsForm.Close();
        LockSession started = null;
        started = new LockSession(() =>
        {
            session = null;
            if (mainWasVisible) ShowMain();
            if (started.FailedAttempts > 0)
                Balloon(started.FailedAttempts + " wrong " + (started.FailedAttempts == 1 ? "attempt" : "attempts") + " while you were away, the last at " + started.LastFailure.ToString("HH:mm") + ". See Settings > Security.");
        });
        session = started;
        session.Start();
    }

    public void ShowMain()
    {
        if (session != null) return;
        if (main == null || main.IsDisposed) main = Config.CasualMode ? (Form)new CasualForm(this) : new MainForm(this);
        main.Show();
        if (main.WindowState == FormWindowState.Minimized) main.WindowState = FormWindowState.Normal;
        main.Activate();
    }

    public void Quit()
    {
        if (session != null) return;
        Quitting = true;
        work.Dispose();
        msgWin.ClearHotkey();
        msgWin.DestroyHandle();
        tray.Visible = false;
        tray.Dispose();
        automation.Dispose();
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        if (bluetooth != null) bluetooth.Dispose();
        Power.RestoreNow();
        EnergySaver.Exit();
        ExitThread();
    }
}

// invisible window that receives the global hotkey and "show yourself" from a second launch
class MessageWindow : NativeWindow
{
    readonly App app;
    bool registered;

    public bool LidOpen = true;   // Windows reports the lid's state as soon as this registers

    public MessageWindow(App app)
    {
        this.app = app;
        CreateHandle(new CreateParams { Caption = "LidGuard.MessageWindow" });
        var lid = Native.LidSwitchState;
        Native.RegisterPowerSettingNotification(Handle, ref lid, 0);
    }

    public bool SetHotkey(uint mods, uint vk)
    {
        ClearHotkey();
        registered = Native.RegisterHotKey(Handle, 1, mods | Native.MOD_NOREPEAT, vk);
        return registered;
    }

    public void ClearHotkey()
    {
        if (!registered) return;
        Native.UnregisterHotKey(Handle, 1);
        registered = false;
    }

    protected override void WndProc(ref Message m)
    {
        // WM_POWERBROADCAST / PBT_POWERSETTINGCHANGE for the lid
        if (m.Msg == 0x218 && (long)m.WParam == 0x8013 && m.LParam != IntPtr.Zero
            && (Guid)Marshal.PtrToStructure(m.LParam, typeof(Guid)) == Native.LidSwitchState)
            LidOpen = Marshal.ReadInt32(m.LParam, 20) != 0;
        if (m.Msg == Native.WM_HOTKEY || (uint)m.Msg == Cli.LockMsg) app.Lock();
        else if ((uint)m.Msg == App.ShowMsg) app.ShowMain();
        else if ((uint)m.Msg == AgentSignals.Message) app.ReadSignals();
        base.WndProc(ref m);
    }
}

// ---------- the wait after wrong passwords ----------
// Counted by a timer, not by the clock on the wall: setting the PC's time forward does not end the wait,
// and setting it back does not stretch it.
class Lockout
{
    readonly Stopwatch since = new Stopwatch();
    double seconds;

    public void Block(double secs) { seconds = secs; since.Restart(); }
    public double Left { get { return since.IsRunning ? Math.Max(0, seconds - since.Elapsed.TotalSeconds) : 0; } }
    // what to tell the person waiting, or null when they may try again
    public string Message { get { double left = Left; return left <= 0 ? null : "Too many attempts. Wait " + (int)Math.Ceiling(left) + "s."; } }
}

// ---------- the lock itself ----------
class LockSession
{
    public const int KeyAfterFails = 5;
    readonly List<CoverForm> covers = new List<CoverForm>();
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 250 };
    readonly Action onUnlocked;
    int pwFails, keyFails;
    readonly Lockout pwLockout = new Lockout(), keyLockout = new Lockout();
    public bool Closing;

    public readonly DateTime Since = DateTime.Now;

    public LockSession(Action onUnlocked) { this.onUnlocked = onUnlocked; onForeground = OnForeground; }

    // wrong passwords and keys this time, for the notice after unlocking
    public int FailedAttempts { get; private set; }
    public DateTime LastFailure { get; private set; }
    UsbKey.Watcher usb;
    int ticks;

    void Failed(string what)
    {
        FailedAttempts++;
        LastFailure = DateTime.Now;
        AttemptLog.Record(what);
        // the third wrong attempt is no typo: tell the phone
        if (FailedAttempts == 3 && PhoneAlerts.OnSecurity)
            PhoneAlerts.Send("Someone is trying to unlock your PC", "3 wrong attempts at the LidGuard cover, the last at " + LastFailure.ToString("HH:mm") + ".", "rotating_light", true);
    }

    // Windows Hello: Windows shows its own prompt above the cover. While it is open the cover lets
    // keys through to that prompt (for a PIN) and does not take the focus back from it.
    public bool Verifying { get; private set; }

    public void TryHello(IntPtr owner)
    {
        if (Verifying || Closing || !Hello.Enabled) return;
        Verifying = true;
        KeyBlock.AllowCredentialUi = true;
        var cover = main;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            bool ok = false;
            try { ok = Hello.Verify(owner, "Unlock LidGuard"); } catch { }
            try
            {
                cover.BeginInvoke((Action)(() =>
                {
                    KeyBlock.AllowCredentialUi = false;
                    Verifying = false;
                    if (Closing) return;
                    if (ok) { AttemptLog.Record("Unlocked with Windows Hello"); Unlock(); }
                    else cover.Keepalive();
                }));
            }
            catch (InvalidOperationException) { KeyBlock.AllowCredentialUi = false; }
        });
    }

    public bool KeyAvailable { get { return pwFails >= KeyAfterFails && Config.HasKey; } }

    public ILiveWallpaper Video;     // live wallpaper, if one is set

    public void Start()
    {
        if (Config.WallpaperMode == "video" && Config.Video.Length > 0 && System.IO.File.Exists(Config.Video))
        {
            if (Loop.Ready)
                Video = new VideoWallpaper(Config.VideoLoop) { Dissolves = false };   // seamless baked clip: just play it
            else
            {
                var parts = VideoWallpaper.ParseSections(Config.VideoSections);
                if (parts.Count == 0) parts.Add(new[] { Config.VideoStart, Config.VideoEnd });
                Video = new VideoWallpaper(Config.Video, parts) { Rate = Config.VideoSpeed };
            }
            Video.Start();
        }
        // cover the screens first so nothing is visible while power settings change
        foreach (var s in Screen.AllScreens)
        {
            var c = new CoverForm(this, s, s.Primary);
            if (s.Primary) main = c;
            covers.Add(c);
            c.Show();
        }
        KeyBlock.Install();
        Guard.Engage();
        // anything that grabs focus (Start, Task View, a touchpad gesture, a pop-up) is pushed straight back
        foreground = Native.SetWinEventHook(3, 3, IntPtr.Zero, onForeground, 0, 0, 2);   // EVENT_SYSTEM_FOREGROUND, skip own process
        SystemEvents.DisplaySettingsChanged += OnDisplays;
        Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED);
        Power.EnterWorkModeAsync();
        SystemEvents.SessionSwitch += OnSessionSwitch;
        if (UsbKey.Configured) usb = new UsbKey.Watcher();
        timer.Tick += (a, b) =>
        {
            Guard.HideTaskbars();
            Guard.StartWatchdog();
            foreach (var c in covers) c.Keepalive();
            CheckForeground();
            // a USB key plugged in since the cover went up (checked once a second)
            if (usb != null && ++ticks % 4 == 0 && usb.KeyArrived())
            {
                AttemptLog.Record("Unlocked with the USB key");
                if (PhoneAlerts.OnSecurity) PhoneAlerts.Send("PC unlocked with the USB key", "At " + DateTime.Now.ToString("HH:mm") + ".", "key");
                Unlock();
            }
        };
        timer.Start();
        foreach (var c in covers) c.Keepalive();
    }

    CoverForm main;
    IntPtr foreground;
    Native.WinEventProc onForeground;

    void OnForeground(IntPtr hook, uint ev, IntPtr h, int obj, int child, uint thread, uint time)
    {
        if (!Closing && main != null) main.Keepalive();
        CheckForeground();
    }

    // Xbox Game Bar draws above every window, so it cannot be covered; it is closed instead
    static readonly string[] Overlays = { "GameBar", "GameBarFTServer", "XboxGameBarWidgets", "XboxPcAppFT" };
    DateTime strayedSince = DateTime.MinValue;
    bool handedToWindows, windowsSignedIn;

    // when another window keeps the focus, the cover could not take it back. An administrator window
    // (Task Manager, from Ctrl+Alt+Del) is out of LidGuard's reach and would take keys LidGuard
    // cannot block, so Windows is locked at once; anything else gets a moment to be pushed back first.
    void CheckForeground()
    {
        if (Closing) return;
        // a new or different virtual desktop is showing: the covers move there before anything else
        bool moved = false;
        foreach (var c in covers) if (!c.IsDisposed && VirtualDesktops.BringHere(c.Handle)) moved = true;
        if (moved)
        {
            if (main != null) main.Keepalive();
            AttemptLog.Record("Cover followed a switch to another virtual desktop");
        }
        IntPtr h = Native.GetForegroundWindow();
        uint pid;
        Native.GetWindowThreadProcessId(h, out pid);
        // no foreground at all is the Ctrl+Alt+Del screen, a UAC prompt or the Windows lock itself
        if (h == IntPtr.Zero || pid == 0 || pid == Native.MyPid) { strayedSince = DateTime.MinValue; return; }
        // the Windows Hello prompt the cover asked for
        if (Verifying && Native.ForegroundProcess() == "CredentialUIBroker") { strayedSince = DateTime.MinValue; return; }
        foreach (var name in Overlays)
            foreach (var p in Process.GetProcessesByName(name))
                using (p) try { p.Kill(); } catch { }
        if (strayedSince == DateTime.MinValue) strayedSince = DateTime.Now;
        // someone who has signed in to Windows since is the owner: keep pushing back, but do not lock again
        if (handedToWindows || windowsSignedIn) return;
        if (Native.IsOutOfReach(pid) || DateTime.Now - strayedSince > TimeSpan.FromSeconds(1.5))
        {
            handedToWindows = true;
            Native.LockWorkStation();
        }
    }

    void OnSessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason != SessionSwitchReason.SessionUnlock || !handedToWindows) return;
        windowsSignedIn = true;
        strayedSince = DateTime.MinValue;
    }

    // a screen plugged in (or a resolution change) while locked gets covered too
    void OnDisplays(object sender, EventArgs e)
    {
        if (Closing) return;
        foreach (var s in Screen.AllScreens)
        {
            if (covers.Exists(c => !c.IsDisposed && c.Bounds.Contains(s.Bounds))) continue;
            var cover = new CoverForm(this, s, false);
            covers.Add(cover);
            cover.Show();
        }
        if (main != null) main.Keepalive();
    }

    public void ApplyTheme() { foreach (var c in covers) c.Apply(); }

    // each returns an error message, or null when unlocked
    public string TryUnlock(string pw)
    {
        string wait = pwLockout.Message;
        if (wait != null) return wait;
        if (Config.Verify(pw)) { Unlock(); return null; }
        pwFails++;
        Failed("Wrong password");
        if (pwFails < 3) return "Wrong password.";
        int secs = 15 * (pwFails - 2);
        pwLockout.Block(secs);
        return "Wrong password. Try again in " + secs + "s.";
    }

    // the secret key has its own lockout, so it is usable as soon as it appears
    public string TryKey(string key)
    {
        if (!KeyAvailable) return "Secret key is not available yet.";
        string wait = keyLockout.Message;
        if (wait != null) return wait;
        if (Config.VerifyKey(key)) { Unlock(); return null; }
        keyFails++;
        Failed("Wrong secret key");
        int secs = 30 * keyFails;
        keyLockout.Block(secs);
        return "Wrong secret key. Try again in " + secs + "s.";
    }

    void Unlock()
    {
        Closing = true;
        timer.Stop();
        KeyBlock.Remove();
        if (foreground != IntPtr.Zero) { Native.UnhookWinEvent(foreground); foreground = IntPtr.Zero; }
        SystemEvents.DisplaySettingsChanged -= OnDisplays;
        SystemEvents.SessionSwitch -= OnSessionSwitch;
        Guard.Release();
        Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
        Power.RestoreAsync();
        foreach (var c in covers) c.Close();
        if (Video != null) { Video.Dispose(); Video = null; }
        onUnlocked();
    }
}
