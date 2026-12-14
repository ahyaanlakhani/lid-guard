// Drives a LidGuard test instance for tests/security/run.ps1: sends keys the way a keyboard
// would, reports which window has the focus, and asks LidGuard to lock.
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

static class Probe
{
    [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] inputs, int size);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    delegate bool EnumProc(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr l);

    [StructLayout(LayoutKind.Sequential)] struct KEYBDINPUT { public ushort vk, scan; public uint flags, time; public IntPtr extra; }
    [StructLayout(LayoutKind.Explicit, Size = 40)] struct INPUT { [FieldOffset(0)] public uint type; [FieldOffset(8)] public KEYBDINPUT k; }

    static void Send(ushort vk, ushort scan, uint flags)
    {
        var i = new INPUT[1];
        i[0].type = 1;
        i[0].k.vk = vk; i[0].k.scan = scan; i[0].k.flags = flags;
        SendInput(1, i, 40);
        Thread.Sleep(30);
    }

    static uint Extended(ushort vk) { return (vk == 0x5B || vk == 0x5C || (vk >= 0x21 && vk <= 0x2E)) ? 1u : 0u; }

    // "5B+47" presses Win, then G, and releases them in reverse order
    static void Combo(string combo)
    {
        var parts = combo.Split('+');
        var vks = new ushort[parts.Length];
        for (int i = 0; i < parts.Length; i++) vks[i] = Convert.ToUInt16(parts[i], 16);
        foreach (var vk in vks) Send(vk, 0, Extended(vk));
        for (int i = vks.Length - 1; i >= 0; i--) Send(vks[i], 0, Extended(vks[i]) | 2);
    }

    static string Foreground()
    {
        IntPtr h = GetForegroundWindow();
        uint pid;
        GetWindowThreadProcessId(h, out pid);
        var title = new StringBuilder(512);
        GetWindowText(h, title, 512);
        string name = "none";
        try { using (var p = Process.GetProcessById((int)pid)) name = p.ProcessName; } catch { }
        return name + "|" + pid + "|" + title;
    }

    static IntPtr MessageWindow(uint pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, l) =>
        {
            uint owner;
            GetWindowThreadProcessId(h, out owner);
            var title = new StringBuilder(64);
            GetWindowText(h, title, 64);
            if (owner == pid && title.ToString() == "LidGuard.MessageWindow") { found = h; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static int Main(string[] args)
    {
        switch (args[0])
        {
            case "fg":
                Console.WriteLine(Foreground());
                return 0;
            case "keys":   // keys 5B+47 w500 1B ...  (wN waits N ms)
                for (int i = 1; i < args.Length; i++)
                    if (args[i].StartsWith("w")) Thread.Sleep(int.Parse(args[i].Substring(1)));
                    else Combo(args[i]);
                Console.WriteLine(Foreground());
                return 0;
            case "type":   // characters as Unicode key presses, the way an on-screen keyboard sends them
                foreach (char c in args[1]) { Send(0, c, 4); Send(0, c, 6); }
                return 0;
            case "lock":   // the same message the lock shortcut sends, so it works whatever has the focus
                IntPtr w = MessageWindow(uint.Parse(args[1]));
                if (w == IntPtr.Zero) { Console.Error.WriteLine("LidGuard window not found"); return 1; }
                PostMessage(w, 0x312, (IntPtr)1, IntPtr.Zero);   // WM_HOTKEY
                return 0;
            case "steal":  // an ordinary app that takes the focus, as a pop-up or a notification click would
                var f = new Form { Text = "LidGuard probe window", TopMost = true, Width = 300, Height = 120 };
                var t = new System.Windows.Forms.Timer { Interval = int.Parse(args[1]) };
                t.Tick += (a, b) => f.Close();
                f.Shown += (a, b) => { f.Activate(); t.Start(); };
                Application.Run(f);
                return 0;
        }
        Console.Error.WriteLine("unknown command");
        return 2;
    }
}
