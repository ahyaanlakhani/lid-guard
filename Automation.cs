using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

// Windows' power mode slider (Best power efficiency / Balanced / Best performance). On battery, a
// session switches to best power efficiency and puts the user's mode back afterwards. The previous
// mode is written down first, so a crash or power cut cannot leave it changed.
static class EnergySaver
{
    [DllImport("powrprof.dll")] static extern uint PowerGetEffectiveOverlayScheme(out Guid mode);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveOverlayScheme(Guid mode);
    static readonly Guid BestEfficiency = new Guid("961cc777-2547-4f9d-8174-7d86181b8a7a");
    static readonly string StateFile = Path.Combine(Config.Dir, "power-mode.txt");

    public static bool Enabled { get { return Config.On("saver.battery", true); } }
    public static bool Active { get { return File.Exists(StateFile); } }

    public static void Enter()
    {
        if (Active) return;
        try
        {
            Guid current;
            if (PowerGetEffectiveOverlayScheme(out current) != 0 || current == BestEfficiency) return;
            Directory.CreateDirectory(Config.Dir);
            File.WriteAllText(StateFile, current.ToString());
            if (PowerSetActiveOverlayScheme(BestEfficiency) != 0) File.Delete(StateFile);
        }
        catch { }
    }

    // also run at startup: a mode left behind by a crash is put back
    public static void Exit()
    {
        if (!Active) return;
        try
        {
            var saved = new Guid(File.ReadAllText(StateFile).Trim());
            if (PowerSetActiveOverlayScheme(saved) == 0) File.Delete(StateFile);
        }
        catch (FormatException) { try { File.Delete(StateFile); } catch { } }
        catch { }
    }
}

// A closed laptop in a bag cannot cool down. Windows does not let ordinary apps read temperatures on
// most PCs, so this watches what heat causes: the CPU slowing itself well below its normal speed while
// it is busy. A thermal sensor is used instead where Windows exposes one. Battery that drains unusually
// fast is reported too.
sealed class HeatGuard : IDisposable
{
    PerformanceCounter performance, utility, thermal;
    int hotSamples;
    DateTime drainFrom = DateTime.MinValue;
    float drainStart;
    bool drainReported;
    public const int Interval = 5000;                 // ms between samples
    const int HotSamples = 24;                         // two minutes of heavy throttling
    const float ThrottledBelow = 40, BusyAbove = 50;   // percent of normal speed, percent busy
    const float ThrottledBelowSaving = 25;             // energy saver slows the CPU down by itself
    const double HotKelvin = 273.15 + 90;

    public static bool Enabled { get { return Config.On("heat.guard", true); } }

    public HeatGuard()
    {
        try
        {
            performance = new PerformanceCounter("Processor Information", "% Processor Performance", "_Total", true);
            utility = new PerformanceCounter("Processor Information", "% Processor Utility", "_Total", true);
            performance.NextValue(); utility.NextValue();
        }
        catch { performance = utility = null; }
        try
        {
            var cat = new PerformanceCounterCategory("Thermal Zone Information");
            var names = cat.GetInstanceNames();
            if (names.Length > 0) { thermal = new PerformanceCounter("Thermal Zone Information", "Temperature", names[0], true); thermal.NextValue(); }
        }
        catch { thermal = null; }
    }

    // one sample; returns a reason to stop when the PC is too warm, otherwise null
    public string Sample()
    {
        try
        {
            if (thermal != null && thermal.NextValue() >= HotKelvin) return "The PC reached " + (int)(thermal.NextValue() - 273.15) + " °C.";
            if (performance == null) return null;
            float perf = performance.NextValue(), busy = utility.NextValue();
            float limit = EnergySaver.Active ? ThrottledBelowSaving : ThrottledBelow;
            hotSamples = perf > 0 && perf < limit && busy > BusyAbove ? hotSamples + 1 : 0;
            return hotSamples >= HotSamples ? "The PC has been slowing itself down to cool off for two minutes." : null;
        }
        catch { return null; }
    }

    // battery dropping 15 points within 15 minutes; reported once per session
    public string Drain()
    {
        var p = SystemInformation.PowerStatus;
        if (p.PowerLineStatus != PowerLineStatus.Offline || p.BatteryLifePercent > 1) { drainFrom = DateTime.MinValue; return null; }
        float now = p.BatteryLifePercent * 100;
        if (drainFrom == DateTime.MinValue || DateTime.Now - drainFrom > TimeSpan.FromMinutes(15)) { drainFrom = DateTime.Now; drainStart = now; return null; }
        if (drainReported || drainStart - now < 15) return null;
        drainReported = true;
        return "Battery fell from " + (int)drainStart + "% to " + (int)now + "% in " + Math.Max(1, (int)(DateTime.Now - drainFrom).TotalMinutes) + " minutes.";
    }

    public void Dispose()
    {
        foreach (var c in new[] { performance, utility, thermal }) if (c != null) c.Dispose();
    }
}

// What the PC does once a session ends because the agents finished: nothing, sleep, hibernate or
// shut down. Sleep, hibernate and shut down wait 60 seconds first, with a window to cancel.
static class FinishAction
{
    public static readonly string[] Names = { "Nothing", "Sleep", "Hibernate", "Shut down" };
    public static string Current { get { string v = Config.Get("finish.action", "Nothing"); return Array.IndexOf(Names, v) >= 0 ? v : "Nothing"; } }

    public static void Run(Action<string> report)
    {
        string action = Current;
        if (action == "Nothing") return;
        var countdown = new FinishCountdown(action);
        countdown.Done += () =>
        {
            try
            {
                if (action == "Sleep") Application.SetSuspendState(PowerState.Suspend, false, false);
                else if (action == "Hibernate")
                {
                    // hibernation may be turned off on this PC: sleep instead
                    if (!Application.SetSuspendState(PowerState.Hibernate, false, false)) Application.SetSuspendState(PowerState.Suspend, false, false);
                }
                else if (action == "Shut down") Process.Start(new ProcessStartInfo("shutdown.exe", "/s /t 0") { CreateNoWindow = true, UseShellExecute = false });
            }
            catch (Exception ex) { report("Could not " + action.ToLowerInvariant() + ": " + ex.Message); }
        };
        countdown.Show();
    }
}

class FinishCountdown : Form
{
    public event Action Done;
    int left = 60;
    readonly Label text;
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 1000 };
    readonly string action;

    public FinishCountdown(string action)
    {
        this.action = action;
        Text = "LidGuard";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowIcon = false;
        TopMost = true;
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Current.Bg;
        Font = Ui.F(10);
        int pad = Ui.S(24), w = Ui.S(320);
        var title = Ui.Lbl("Your agents finished", Ui.F(13, "Semibold"));
        title.SetBounds(pad, pad, w, Ui.S(28));
        text = Ui.Lbl("", Ui.F(10), "muted");
        text.SetBounds(pad, title.Bottom + Ui.S(6), w, Ui.S(40));
        var cancel = new RButton { Text = "Cancel", Primary = true, Font = Ui.F(10, "Semibold") };
        cancel.SetBounds(pad, text.Bottom + Ui.S(14), w, Ui.S(40));
        cancel.Click += (a, e) => Close();
        Controls.AddRange(new Control[] { title, text, cancel });
        ClientSize = new Size(w + pad * 2, cancel.Bottom + pad);
        CancelButton = cancel;
        Update(false);
        timer.Tick += (a, e) => Update(true);
        timer.Start();
        FormClosed += (a, e) => timer.Dispose();
        Ui.Retheme(this);
    }

    void Update(bool tick)
    {
        if (tick) left--;
        text.Text = action + " in " + left + " seconds.";
        if (left > 0) return;
        timer.Stop();
        Close();
        if (Done != null) Done();
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.TitleBar(this); }
}

// Starts keeping the PC awake on its own: when the charger is plugged in, when a monitor is
// connected, or when an agent starts working. Casual mode only: privacy mode never locks on its own.
sealed class Triggers
{
    public static bool OnCharger { get { return Config.On("trigger.charger"); } }
    public static bool OnMonitor { get { return Config.On("trigger.monitor"); } }
    public static bool OnAgent { get { return Config.On("trigger.agent"); } }

    PowerLineStatus lastPower = SystemInformation.PowerStatus.PowerLineStatus;
    int lastScreens = Screen.AllScreens.Length;

    // checked every few seconds; returns what fired, or null
    public string Check()
    {
        var power = SystemInformation.PowerStatus.PowerLineStatus;
        int screens = Screen.AllScreens.Length;
        string fired = null;
        if (OnCharger && lastPower == PowerLineStatus.Offline && power == PowerLineStatus.Online) fired = "charger";
        else if (OnMonitor && screens > lastScreens) fired = "monitor";
        lastPower = power;
        lastScreens = screens;
        return fired;
    }
}

// Command-line control. A tray app has no console of its own, so output goes to the console it was
// started from.
static class Cli
{
    [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
    public static readonly uint LockMsg = Native.RegisterWindowMessage("LidGuard.Lock");

    // lidguard.cmd, next to LidGuard.exe, waits for the answer; a window app on its own does not
    public const string Help =
        "lidguard.cmd <command>   (in LidGuard's install folder)\n\n" +
        "--lock\n" +
        "    Put up the privacy cover (LidGuard must be running)\n" +
        "--status\n" +
        "    Is the cover up? Exit code 0 not locked, 1 locked,\n" +
        "    2 LidGuard not running\n" +
        "--awake-while <pid>\n" +
        "    Keep the PC awake until that process exits\n" +
        "--awake-for <minutes>\n" +
        "    Keep the PC awake for that many minutes\n" +
        "--agent-signal <agent> <state>\n" +
        "    For agent hooks: needs-input, finished or working\n" +
        "--background\n" +
        "    Start in the tray without opening the window\n";

    static void Say(string text)
    {
        AttachConsole(-1);   // ATTACH_PARENT_PROCESS
        try { Console.WriteLine(); Console.WriteLine(text); } catch { }
    }

    static bool Running
    {
        get
        {
            Mutex m;
            if (!Mutex.TryOpenExisting("LidGuard.SingleInstance", out m)) return false;
            m.Dispose();
            return true;
        }
    }

    // returns an exit code, or null when the arguments are not a command (normal start)
    public static int? Run(string[] args)
    {
        if (args.Length == 0) return null;
        switch (args[0])
        {
            case "--help": case "-h": case "/?":
                Say(Help); return 0;
            case "--agent-signal":
                return args.Length >= 3 ? AgentSignals.Write(args[1], args[2]) : 2;
            case "--lock":
                if (!Running) { Say("LidGuard is not running."); return 2; }
                Native.PostMessage(Native.HWND_BROADCAST, LockMsg, IntPtr.Zero, IntPtr.Zero);
                return 0;
            case "--status":
                bool locked = File.Exists(Path.Combine(Config.Dir, "guard.txt"));
                if (!Running) { Say("LidGuard is not running."); return 2; }
                Say(locked ? "Locked: the privacy cover is up." : "Not locked.");
                return locked ? 1 : 0;
            case "--awake-while":
            case "--awake-for":
                int n;
                if (args.Length < 2 || !int.TryParse(args[1], out n) || n <= 0) { Say(Help); return 2; }
                return KeepAwake(args[0] == "--awake-while" ? n : 0, args[0] == "--awake-for" ? n : 0);
        }
        return null;
    }

    // keeps the system (not the lid action) awake from this small process; nothing to restore after
    static int KeepAwake(int pid, int minutes)
    {
        Process target = null;
        if (pid > 0)
        {
            try { target = Process.GetProcessById(pid); }
            catch (ArgumentException) { Say("No process with id " + pid + "."); return 2; }
        }
        Say(pid > 0 ? "Keeping the PC awake until process " + pid + " exits." : "Keeping the PC awake for " + minutes + " minutes.");
        Native.SetThreadExecutionState(Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED);
        if (target != null) using (target) target.WaitForExit();
        else Thread.Sleep(TimeSpan.FromMinutes(minutes));
        Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
        return 0;
    }
}
