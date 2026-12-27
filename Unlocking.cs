using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Threading;
using Windows.Devices.Enumeration;
using Windows.Foundation;
using Windows.Security.Credentials.UI;

// A USB stick that unlocks the cover when it is plugged in. The stick holds a random token; LidGuard
// keeps only a salted hash of the token together with the stick's volume serial, so a copy of the file
// on another stick does not work. The stick has to be plugged in after the cover went up: one that was
// left in the PC does not unlock it.
static class UsbKey
{
    public const string FileName = "LidGuard.key";
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern bool GetVolumeInformation(string root, StringBuilder name, int nameSize, out uint serial, out uint maxLen, out uint flags, StringBuilder fs, int fsSize);

    public static bool Configured { get { return Config.Get("usbkey").Length > 0; } }

    public static List<DriveInfo> Removable()
    {
        var list = new List<DriveInfo>();
        foreach (var d in DriveInfo.GetDrives())
            try { if (d.DriveType == DriveType.Removable && d.IsReady) list.Add(d); } catch { }
        return list;
    }

    static string Serial(string root)
    {
        uint serial, max, flags;
        return GetVolumeInformation(root, null, 0, out serial, out max, out flags, null, 0) ? serial.ToString("X8") : "";
    }

    public static void Create(DriveInfo drive)
    {
        var bytes = new byte[32];
        using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        string token = Convert.ToBase64String(bytes), root = drive.RootDirectory.FullName;
        File.WriteAllText(Path.Combine(root, FileName), token);
        Config.Set("usbkey", Config.Seal(token + "|" + Serial(root)));
    }

    public static void Forget() { Config.Set("usbkey", ""); }

    // true when the stick at this root is the key
    public static bool Opens(string root)
    {
        try
        {
            string file = Path.Combine(root, FileName);
            if (!Configured || !File.Exists(file) || new FileInfo(file).Length > 1024) return false;
            return Config.Matches(File.ReadAllText(file).Trim() + "|" + Serial(root), Config.Get("usbkey"));
        }
        catch { return false; }
    }

    // for the lock: reports sticks that arrive after it started
    public sealed class Watcher
    {
        readonly HashSet<string> present = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public Watcher() { foreach (var d in Removable()) present.Add(d.RootDirectory.FullName); }

        public bool KeyArrived()
        {
            var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var d in Removable()) now.Add(d.RootDirectory.FullName);
            bool opened = false;
            foreach (var root in now) if (!present.Contains(root) && Opens(root)) opened = true;
            present.Clear();
            present.UnionWith(now);   // a stick that was pulled out and plugged back in counts as arriving again
            return opened;
        }
    }
}

// Wrong passwords and secret keys typed at the cover, and how it was unlocked: shown after unlocking
// and in Settings. Kept on this PC only (attempts.log), never the text that was typed.
static class AttemptLog
{
    static readonly string FilePath = Path.Combine(Config.Dir, "attempts.log");
    const int Keep = 200;

    public static void Record(string what)
    {
        try
        {
            Directory.CreateDirectory(Config.Dir);
            var lines = new List<string>(File.Exists(FilePath) ? File.ReadAllLines(FilePath) : new string[0]);
            lines.Add(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + what);
            if (lines.Count > Keep) lines.RemoveRange(0, lines.Count - Keep);
            File.WriteAllLines(FilePath, lines);
        }
        catch { }
    }

    public static List<string> Recent(int count)
    {
        var result = new List<string>();
        try
        {
            if (!File.Exists(FilePath)) return result;
            var lines = File.ReadAllLines(FilePath);
            for (int i = lines.Length - 1; i >= 0 && result.Count < count; i--) result.Add(lines[i]);
        }
        catch { }
        return result;
    }

    public static void Clear() { try { File.Delete(FilePath); } catch { } }
}

// Windows' own runtime APIs, reached from .NET Framework without the newer helper libraries: an async
// call is waited on by polling its status, at most for the time given.
static class WinRt
{
    public static T Wait<T>(IAsyncOperation<T> op, int timeoutMs = 15000)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (op.Status == AsyncStatus.Started)
        {
            if (DateTime.UtcNow > until) { op.Cancel(); throw new TimeoutException(); }
            Thread.Sleep(25);
        }
        if (op.Status != AsyncStatus.Completed) throw op.ErrorCode ?? new InvalidOperationException(op.Status.ToString());
        return op.GetResults();
    }
}

// Windows Hello (face, fingerprint or PIN) as another way to unlock the cover. Windows draws the prompt
// and checks it; LidGuard only learns whether it passed.
static class Hello
{
    [ComImport, Guid("39E050C3-4E74-441A-8DC0-B81104DF949C"), InterfaceType(ComInterfaceType.InterfaceIsIInspectable)]
    interface IUserConsentVerifierInterop
    {
        [return: MarshalAs(UnmanagedType.IInspectable)]
        object RequestVerificationForWindowAsync(IntPtr appWindow, [MarshalAs(UnmanagedType.HString)] string message, [In] ref Guid riid);
    }
    // IAsyncOperation<UserConsentVerificationResult>
    static Guid AsyncResultId = new Guid("FD596FFD-2318-558F-9DBE-D21DF43764A5");

    public static bool Enabled { get { return Config.On("hello.unlock"); } }

    public static string Availability()
    {
        try { return WinRt.Wait(UserConsentVerifier.CheckAvailabilityAsync()).ToString(); }
        catch (Exception ex) { return "Unavailable (" + ex.GetType().Name + ")"; }
    }

    public static bool Available { get { return Availability() == "Available"; } }

    // blocks until the person finishes with the Windows prompt; true when Windows verified them
    public static bool Verify(IntPtr owner, string message)
    {
        var interop = (IUserConsentVerifierInterop)WindowsRuntimeMarshal.GetActivationFactory(typeof(UserConsentVerifier));
        var op = (IAsyncOperation<UserConsentVerificationResult>)interop.RequestVerificationForWindowAsync(owner, message, ref AsyncResultId);
        return WinRt.Wait(op, 120000) == UserConsentVerificationResult.Verified;
    }
}

// Locks when a chosen Bluetooth device (usually a phone or a watch) disconnects, like Windows' Dynamic
// Lock. A phone may drop the connection while it sleeps, so the device has to stay away for a while.
sealed class BluetoothWatch : IDisposable
{
    const string ConnectedKey = "System.Devices.Aep.IsConnected";
    // classic Bluetooth and Bluetooth LE
    const string Paired = "(System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" OR System.Devices.Aep.ProtocolId:=\"{bb7bb05e-5972-42b5-94fc-76eaa7084d49}\") AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";
    public static bool Enabled { get { return Config.On("bt.lock") && Config.Get("bt.id").Length > 0; } }
    public static readonly TimeSpan Away = TimeSpan.FromSeconds(30);

    public sealed class Device { public string Id, Name; public bool Connected; public override string ToString() { return Name; } }

    public static List<Device> PairedDevices()
    {
        var list = new List<Device>();
        foreach (var d in WinRt.Wait(DeviceInformation.FindAllAsync(Paired, new[] { ConnectedKey }, DeviceInformationKind.AssociationEndpoint)))
            if (!string.IsNullOrEmpty(d.Name)) list.Add(new Device { Id = d.Id, Name = d.Name, Connected = IsConnected(d) });
        return list;
    }

    static bool IsConnected(DeviceInformation d)
    {
        object v;
        return d.Properties.TryGetValue(ConnectedKey, out v) && v is bool && (bool)v;
    }

    readonly Timer timer;
    readonly Action onAway;
    bool seen;
    DateTime goneSince = DateTime.MinValue;

    // onAway runs on a background thread once the device has been gone for Away
    public BluetoothWatch(Action onAway)
    {
        this.onAway = onAway;
        timer = new Timer(_ => Check(), null, 0, 10000);
    }

    void Check()
    {
        if (!Enabled) { seen = false; goneSince = DateTime.MinValue; return; }
        bool connected;
        try { connected = IsConnected(WinRt.Wait(DeviceInformation.CreateFromIdAsync(Config.Get("bt.id"), new[] { ConnectedKey }, DeviceInformationKind.AssociationEndpoint))); }
        catch { return; }   // the radio is off or busy: decide nothing
        if (connected) { seen = true; goneSince = DateTime.MinValue; return; }
        if (!seen) return;   // only a device that was here can walk away
        if (goneSince == DateTime.MinValue) { goneSince = DateTime.Now; return; }
        if (DateTime.Now - goneSince < Away) return;
        seen = false;
        goneSince = DateTime.MinValue;
        onAway();
    }

    public void Dispose() { timer.Dispose(); }
}

// Virtual desktops: a cover only exists on the desktop it was opened on, so a new desktop (Win+Ctrl+D)
// or a switch to another one would show the real desktop. Windows lets an app move its own windows
// to another desktop; the lock uses that to bring every cover to whichever desktop is showing.
static class VirtualDesktops
{
    [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IVirtualDesktopManager
    {
        [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr window, out int onCurrent);
        [PreserveSig] int GetWindowDesktopId(IntPtr window, out Guid desktop);
        [PreserveSig] int MoveWindowToDesktop(IntPtr window, ref Guid desktop);
    }

    static IVirtualDesktopManager manager;
    static bool unavailable;

    // created on first use, on the window thread
    static IVirtualDesktopManager Manager
    {
        get
        {
            if (manager == null && !unavailable)
                try { manager = (IVirtualDesktopManager)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A"))); }
                catch { unavailable = true; }
            return manager;
        }
    }

    // true when the window is on the desktop that is showing (or when Windows cannot say)
    public static bool IsShowing(IntPtr window)
    {
        var m = Manager;
        int on;
        return m == null || m.IsWindowOnCurrentVirtualDesktop(window, out on) != 0 || on != 0;
    }

    // the desktop that is showing, as Explorer records it (Windows 11, then the Windows 10 location)
    public static Guid Current
    {
        get
        {
            foreach (var key in new[] { @"Software\Microsoft\Windows\CurrentVersion\Explorer\SessionInfo\" + System.Diagnostics.Process.GetCurrentProcess().SessionId + @"\VirtualDesktops",
                                        @"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops" })
                try
                {
                    using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(key))
                    {
                        var bytes = k == null ? null : k.GetValue("CurrentVirtualDesktop") as byte[];
                        if (bytes != null && bytes.Length == 16) return new Guid(bytes);
                    }
                }
                catch { }
            return Guid.Empty;
        }
    }

    // moves the window to the desktop that is showing; true when it had to move
    public static bool BringHere(IntPtr window)
    {
        try
        {
            if (IsShowing(window)) return false;
            var id = Current;
            return id != Guid.Empty && Manager.MoveWindowToDesktop(window, ref id) == 0;
        }
        catch { return false; }
    }
}
