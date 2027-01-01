using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

// Checks for the 1.1 features that run without a desktop: agent detection, agent signals, the
// Claude Code and Codex connectors, stored settings, the update check's version parsing and the
// finish de-duplication. Everything happens in temporary folders.
static class FeatureTests
{
    static int failures;
    static void Check(string name, bool ok) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name); if (!ok) failures++; }

    static int Main()
    {
        string root = Path.Combine(Path.GetTempPath(), "lidguard-features-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(root);
        // before anything touches Config: its folder is read once
        Environment.SetEnvironmentVariable("LIDGUARD_HOME", Path.Combine(root, "home"));
        Environment.SetEnvironmentVariable("CLAUDE_CONFIG_DIR", Path.Combine(root, "claude"));
        Environment.SetEnvironmentVariable("CODEX_HOME", Path.Combine(root, "codex"));
        try
        {
            AgentDetection();
            Signals();
            ClaudeConnector();
            CodexConnector();
            Settings();
            Versions();
            FinishDedupe();
            Desktops();
            PasswordChecks();
        }
        finally { try { Directory.Delete(root, true); } catch { } }
        Console.WriteLine(failures == 0 ? "Feature checks passed." : failures + " feature check(s) failed.");
        return failures == 0 ? 0 : 1;
    }

    static void AgentDetection()
    {
        Check("Copilot CLI from npm is an agent", AgentWatch.AgentKind("node.exe", null, "node C:/npm/node_modules/@github/copilot/index.js") == "Copilot CLI");
        Check("Amp from npm is an agent", AgentWatch.AgentKind("node.exe", null, "node C:\\npm\\node_modules\\@sourcegraph\\amp\\dist\\main.js") == "Amp");
        Check("OpenCode executable is an agent", AgentWatch.AgentKind("opencode.exe", null, null) == "OpenCode");
        Check("Cursor Agent executable is an agent", AgentWatch.AgentKind("cursor-agent.exe", null, null) == "Cursor Agent");
        Check("Aider through python is an agent", AgentWatch.AgentKind("python.exe", null, "python -m aider --model x") == "Aider");
        Check("the Microsoft Copilot app is not an agent", AgentWatch.AgentKind("Copilot.exe", "C:\\Program Files\\WindowsApps\\Microsoft.Copilot_1.0\\Copilot.exe", null) == null);
        Check("Copilot CLI executable is an agent", AgentWatch.AgentKind("copilot.exe", "C:\\Users\\x\\AppData\\Roaming\\npm\\copilot.exe", null) == "Copilot CLI");
        Check("an unrelated python script is not an agent", AgentWatch.AgentKind("python.exe", null, "python manage.py runserver") == null);
        Check("every known agent has a short name for signals", Array.TrueForAll(new[] { "claude", "codex", "gemini", "cursor-agent", "copilot", "opencode", "amp", "aider" }, n => AgentSignals.AgentName(n) != null));
    }

    static void Signals()
    {
        var reader = new AgentSignals.Reader();
        Check("a signal is accepted", AgentSignals.Write("claude", AgentSignals.NeedsInput) == 0);
        Check("an unknown state is refused", AgentSignals.Write("claude", "sleeping") == 2);
        Check("an unknown agent is refused", AgentSignals.Write("notepad", AgentSignals.Finished) == 2);
        AgentSignals.Write("codex", AgentSignals.Finished);
        var read = reader.ReadNew();
        Check("the reader gets both signals, in order", read.Count == 2 && read[0].Agent == "Claude Code" && read[0].State == AgentSignals.NeedsInput && read[1].Agent == "Codex");
        Check("signals are read once", reader.ReadNew().Count == 0);
        AgentSignals.Write("amp", AgentSignals.Working);
        Check("a later signal is read on its own", reader.ReadNew().Count == 1);
        Check("a new reader skips signals from before it started", new AgentSignals.Reader().ReadNew().Count == 0);
    }

    static Dictionary<string, object> ReadJson(string path) { return (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(File.ReadAllText(path)); }

    static void ClaudeConnector()
    {
        string path = AgentHooks.ClaudeSettings;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        // someone's existing settings, with a hook of their own
        File.WriteAllText(path, "{\"model\":\"opus\",\"hooks\":{\"Stop\":[{\"matcher\":\"\",\"hooks\":[{\"type\":\"command\",\"command\":\"say done\"}]}]}}");
        Check("connecting Claude Code succeeds", AgentHooks.ConnectClaude(true) == null);
        var json = ReadJson(path);
        var hooks = (Dictionary<string, object>)json["hooks"];
        Check("other settings are kept", (string)json["model"] == "opus");
        Check("the user's own Stop hook is kept", File.ReadAllText(path).Contains("say done") && ((object[])hooks["Stop"]).Length == 2);
        Check("three events report to LidGuard", hooks.ContainsKey("Notification") && hooks.ContainsKey("UserPromptSubmit") && AgentHooks.ClaudeConnected);
        Check("a backup of the original was kept", File.Exists(path + ".lidguard-backup"));
        AgentHooks.ConnectClaude(true);
        Check("connecting twice does not add twice", ((object[])((Dictionary<string, object>)ReadJson(path)["hooks"])["Stop"]).Length == 2);
        Check("disconnecting succeeds", AgentHooks.ConnectClaude(false) == null && !AgentHooks.ClaudeConnected);
        var after = (Dictionary<string, object>)ReadJson(path)["hooks"];
        Check("disconnecting leaves only the user's hook", after.Count == 1 && ((object[])after["Stop"]).Length == 1 && File.ReadAllText(path).Contains("say done"));
        File.WriteAllText(path, "[1,2]");
        Check("a settings file of another shape is left alone", AgentHooks.ConnectClaude(true) != null && File.ReadAllText(path) == "[1,2]");
    }

    static void CodexConnector()
    {
        string path = AgentHooks.CodexConfig;
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllLines(path, new[] { "model = \"gpt-5\"", "", "[mcp_servers.docs]", "command = \"docs\"" });
        Check("connecting Codex succeeds", AgentHooks.ConnectCodex(true) == null && AgentHooks.CodexConnected);
        var lines = File.ReadAllLines(path);
        int notify = Array.FindIndex(lines, l => l.StartsWith("notify")), table = Array.FindIndex(lines, l => l.StartsWith("["));
        Check("notify sits before the first table, as TOML requires", notify >= 0 && notify < table);
        Check("the rest of the config is kept", File.ReadAllText(path).Contains("model = \"gpt-5\"") && File.ReadAllText(path).Contains("command = \"docs\""));
        Check("disconnecting Codex removes only LidGuard's line", AgentHooks.ConnectCodex(false) == null && !AgentHooks.CodexConnected && File.ReadAllLines(path).Length == 4);
        File.WriteAllLines(path, new[] { "notify = [\"my-notifier\"]" });
        Check("another notify program is never replaced", AgentHooks.ConnectCodex(true) != null && File.ReadAllText(path).Contains("my-notifier") && !AgentHooks.CodexConnected);
    }

    static void Settings()
    {
        Config.Set("ntfy.topic", "lidguard-test");
        Config.Set("trigger.charger", true);
        Check("a stored setting reads back", Config.Get("ntfy.topic") == "lidguard-test" && Config.On("trigger.charger"));
        Check("a missing setting uses its default", Config.On("not.there", true) && Config.Get("not.there", "x") == "x");
        string text = File.ReadAllText(Path.Combine(Config.Dir, "config.txt"));
        Check("new settings are saved next to the old ones", text.Contains("ntfy.topic=lidguard-test") && text.Contains("hotkey="));
        string sealedValue = Config.Seal("token|ABCD1234");
        Check("a sealed secret matches only itself", Config.Matches("token|ABCD1234", sealedValue) && !Config.Matches("token|FFFF0000", sealedValue) && !sealedValue.Contains("token"));
        Check("a new ntfy topic is long and random", PhoneAlerts.NewTopic().Length >= 24 && PhoneAlerts.NewTopic() != PhoneAlerts.NewTopic());
        Check("the finish action falls back to Nothing", FinishAction.Current == "Nothing");
        AttemptLog.Record("Wrong password");
        Check("attempts are recorded without what was typed", AttemptLog.Recent(5).Count == 1 && AttemptLog.Recent(5)[0].EndsWith("Wrong password"));
    }

    static void Versions()
    {
        Check("v1.2.0 parses", Updates.Parse("v1.2.0") == new Version(1, 2, 0, 0));
        Check("1.2 parses as 1.2.0.0", Updates.Parse("1.2") == new Version(1, 2, 0, 0));
        Check("a tag that is not a version is ignored", Updates.Parse("nightly") == null);
        Check("this build is 1.1.0", Updates.Current == new Version(1, 1, 0, 0));
    }

    static void Desktops()
    {
        // what the lock relies on to follow a virtual desktop switch; on a PC without virtual desktops
        // (or a build server) Windows cannot say, and nothing is moved
        Check("an unknown window counts as showing, so nothing is moved", VirtualDesktops.IsShowing(IntPtr.Zero) && !VirtualDesktops.BringHere(IntPtr.Zero));
        // where Windows keeps a list of virtual desktops, the one showing is in it
        var ids = new List<Guid>();
        using (var k = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops"))
        {
            var raw = k == null ? null : k.GetValue("VirtualDesktopIDs") as byte[];
            if (raw != null) for (int i = 0; i + 16 <= raw.Length; i += 16) { var g = new byte[16]; Array.Copy(raw, i, g, 0, 16); ids.Add(new Guid(g)); }
        }
        if (ids.Count > 0) Check("the showing virtual desktop is one Windows lists", ids.Contains(VirtualDesktops.Current));
        else Console.WriteLine("SKIP the showing virtual desktop (this PC has no virtual desktop list)");
    }

    static void PasswordChecks()
    {
        Config.SetPassword("right one");
        Check("the right password opens", Config.Verify("right one"));
        Check("a wrong or empty password does not", !Config.Verify("right One") && !Config.Verify(""));
        string sealedKey = Config.Seal("stick");
        Check("a sealed secret matches only itself", Config.Matches("stick", sealedKey) && !Config.Matches("other", sealedKey));
        var flags = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static;
        var salt = typeof(Config).GetField("salt", flags);
        var hash = typeof(Config).GetField("hash", flags);
        object goodSalt = salt.GetValue(null), goodHash = hash.GetValue(null);
        bool refused = true;
        foreach (var bad in new[] { "", "not base64!", "AAAA" })
            try
            {
                hash.SetValue(null, bad);
                if (Config.Verify("right one") || Config.Verify("")) refused = false;
                hash.SetValue(null, goodHash);
                salt.SetValue(null, bad);
                if (Config.Verify("right one") || Config.Verify("")) refused = false;
                salt.SetValue(null, goodSalt);
            }
            catch (Exception) { refused = false; }
        hash.SetValue(null, goodHash); salt.SetValue(null, goodSalt);
        Check("damaged password settings refuse everything without an error", refused);
        var wait = new Lockout();
        Check("nobody waits before a wrong password", wait.Message == null);
        wait.Block(0.3);
        Check("a wait says how long is left", wait.Message == "Too many attempts. Wait 1s.");
        System.Threading.Thread.Sleep(400);
        Check("and ends by itself", wait.Message == null);
    }

    static void FinishDedupe()
    {
        using (var watch = new AgentWatch())
        {
            var events = new List<AgentWatch.Event>();
            watch.OnEvent = e => { lock (events) events.Add(e); };
            var t = DateTime.Now;
            watch.Apply(new AgentSignals.Signal { Time = t, Agent = "Claude Code", State = AgentSignals.Finished });
            watch.Apply(new AgentSignals.Signal { Time = t.AddSeconds(50), Agent = "Claude Code", State = AgentSignals.Finished });
            watch.Apply(new AgentSignals.Signal { Time = t.AddSeconds(60), Agent = "Claude Code", State = AgentSignals.NeedsInput });
            lock (events)
            {
                Check("two turns finishing 50 s apart are both reported", events.FindAll(e => !e.Started && !e.NeedsInput).Count == 2);
                Check("a needs-input signal is reported", events.Exists(e => e.NeedsInput && e.Name == "Claude Code"));
            }
        }
    }
}
