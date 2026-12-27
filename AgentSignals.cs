using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Signals an agent sends about itself, which CPU use alone cannot show: that it is waiting for you
// (a permission prompt or a question) or that it finished its turn. Claude Code sends them through
// hooks and Codex through its notify program; both run "LidGuard.exe --agent-signal <agent> <state>".
// Each signal is a line in agent-signals.txt; the running LidGuard is told to read it.
static class AgentSignals
{
    public const string NeedsInput = "needs-input", Finished = "finished", Working = "working";
    public static readonly uint Message = Native.RegisterWindowMessage("LidGuard.AgentSignal");
    static readonly string FilePath = Path.Combine(Config.Dir, "agent-signals.txt");
    const long MaxBytes = 64 * 1024;

    public sealed class Signal { public DateTime Time; public string Agent; public string State; }

    // the display name for the short name used on the command line
    public static string AgentName(string shortName)
    {
        switch ((shortName ?? "").ToLowerInvariant())
        {
            case "claude": case "claude-code": return "Claude Code";
            case "codex": return "Codex";
            case "gemini": return "Gemini CLI";
            case "cursor": case "cursor-agent": return "Cursor Agent";
            case "copilot": return "Copilot CLI";
            case "opencode": return "OpenCode";
            case "amp": return "Amp";
            case "aider": return "Aider";
            default: return null;
        }
    }

    // --agent-signal: runs in its own short-lived process, called by the agent
    public static int Write(string agent, string state)
    {
        string name = AgentName(agent);
        if (name == null || (state != NeedsInput && state != Finished && state != Working)) return 2;
        string line = DateTime.UtcNow.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + name + "|" + state + Environment.NewLine;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                Directory.CreateDirectory(Config.Dir);
                using (var f = new FileStream(FilePath, FileMode.Append, FileAccess.Write, FileShare.ReadWrite))
                {
                    var bytes = Encoding.UTF8.GetBytes(line);
                    f.Write(bytes, 0, bytes.Length);
                }
                Native.PostMessage(Native.HWND_BROADCAST, Message, IntPtr.Zero, IntPtr.Zero);
                return 0;
            }
            catch (IOException) { Thread.Sleep(40); }
            catch (UnauthorizedAccessException) { return 1; }
        }
        return 1;
    }

    // the running app's reader: returns signals written since the last call
    public sealed class Reader
    {
        long offset;

        public Reader()
        {
            // signals from before this start describe sessions that are long gone
            try { offset = File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0; } catch { offset = 0; }
        }

        public List<Signal> ReadNew()
        {
            var found = new List<Signal>();
            try
            {
                if (!File.Exists(FilePath)) { offset = 0; return found; }
                using (var f = new FileStream(FilePath, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
                {
                    if (f.Length < offset) offset = 0;
                    f.Seek(offset, SeekOrigin.Begin);
                    var text = new StreamReader(f, Encoding.UTF8).ReadToEnd();
                    int end = text.LastIndexOf('\n');
                    if (end < 0) return found;
                    offset += Encoding.UTF8.GetByteCount(text.Substring(0, end + 1));
                    foreach (var raw in text.Substring(0, end).Split('\n'))
                    {
                        var p = raw.Trim().Split('|');
                        long ticks;
                        if (p.Length != 3 || !long.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out ticks)) continue;
                        found.Add(new Signal { Time = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime(), Agent = p[1], State = p[2] });
                    }
                    // everything has been read: start the file over so it never grows
                    if (offset > MaxBytes && offset == f.Length) { f.SetLength(0); offset = 0; }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return found;
        }
    }
}

// Connects Claude Code and Codex to LidGuard, and disconnects them again. Both edit the agent's own
// settings file: only LidGuard's entries are added or removed, a backup is kept next to the file, and
// a setting LidGuard did not write is never changed.
static class AgentHooks
{
    const string Marker = "--agent-signal";
    static readonly string[] ClaudeEvents = { "Notification", "Stop", "UserPromptSubmit" };

    static string Exe { get { return System.Windows.Forms.Application.ExecutablePath; } }

    public static string ClaudeSettings
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
            return Path.Combine(dir, "settings.json");
        }
    }

    public static string CodexConfig
    {
        get
        {
            string dir = Environment.GetEnvironmentVariable("CODEX_HOME");
            if (string.IsNullOrEmpty(dir)) dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
            return Path.Combine(dir, "config.toml");
        }
    }

    static string StateFor(string hookEvent)
    {
        return hookEvent == "Notification" ? AgentSignals.NeedsInput : hookEvent == "Stop" ? AgentSignals.Finished : AgentSignals.Working;
    }

    static string Command(string agent, string state) { return "\"" + Exe + "\" " + Marker + " " + agent + " " + state; }

    // ----- Claude Code: hooks in settings.json -----

    public static bool ClaudeConnected
    {
        get
        {
            try { return File.Exists(ClaudeSettings) && File.ReadAllText(ClaudeSettings).Contains(Marker + " claude"); }
            catch { return false; }
        }
    }

    // returns null on success, or the reason it could not
    public static string ConnectClaude(bool connect)
    {
        try
        {
            string path = ClaudeSettings;
            var root = new Dictionary<string, object>();
            if (File.Exists(path))
            {
                string text = File.ReadAllText(path);
                if (text.Trim().Length > 0)
                {
                    root = new JavaScriptSerializer().DeserializeObject(text) as Dictionary<string, object>;
                    if (root == null) return "Claude Code's settings.json is not a JSON object, so it was left unchanged.";
                }
            }
            object hooksValue;
            var hooks = root.TryGetValue("hooks", out hooksValue) ? hooksValue as Dictionary<string, object> : null;
            if (hooksValue != null && hooks == null) return "The hooks setting has an unexpected shape, so it was left unchanged.";
            if (hooks == null) hooks = new Dictionary<string, object>();

            foreach (var ev in ClaudeEvents)
            {
                object existing;
                var groups = new List<object>();
                if (hooks.TryGetValue(ev, out existing))
                {
                    var list = existing as object[];
                    if (list == null) return "The " + ev + " hooks have an unexpected shape, so nothing was changed.";
                    foreach (var g in list) if (!IsOurs(g)) groups.Add(g);
                }
                if (connect)
                    groups.Add(new Dictionary<string, object>
                    {
                        { "matcher", "" },
                        { "hooks", new object[] { new Dictionary<string, object> { { "type", "command" }, { "command", Command("claude", StateFor(ev)) } } } }
                    });
                if (groups.Count > 0) hooks[ev] = groups.ToArray(); else hooks.Remove(ev);
            }
            if (hooks.Count > 0) root["hooks"] = hooks; else root.Remove("hooks");

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path) && !File.Exists(path + ".lidguard-backup")) File.Copy(path, path + ".lidguard-backup");
            File.WriteAllText(path, Json.Pretty(root) + Environment.NewLine, new UTF8Encoding(false));
            return null;
        }
        catch (Exception ex) { return "Could not update Claude Code settings: " + ex.Message; }
    }

    static bool IsOurs(object group)
    {
        var g = group as Dictionary<string, object>;
        object inner;
        if (g == null || !g.TryGetValue("hooks", out inner) || !(inner is object[])) return false;
        foreach (var h in (object[])inner)
        {
            var d = h as Dictionary<string, object>;
            object cmd;
            if (d != null && d.TryGetValue("command", out cmd) && cmd is string && ((string)cmd).Contains(Marker + " claude")) return true;
        }
        return false;
    }

    // ----- Codex: the notify program in config.toml -----

    public static bool CodexConnected
    {
        get
        {
            try { return File.Exists(CodexConfig) && File.ReadAllText(CodexConfig).Contains(Marker + "', 'codex'"); }
            catch { return false; }
        }
    }

    public static string ConnectCodex(bool connect)
    {
        try
        {
            string path = CodexConfig;
            var lines = new List<string>(File.Exists(path) ? File.ReadAllLines(path) : new string[0]);
            int firstTable = lines.FindIndex(l => l.TrimStart().StartsWith("["));
            int top = firstTable < 0 ? lines.Count : firstTable;
            int notify = -1;
            for (int i = 0; i < top; i++) if (lines[i].TrimStart().StartsWith("notify") && lines[i].Contains("=")) notify = i;

            bool ours = notify >= 0 && lines[notify].Contains(Marker);
            if (connect)
            {
                if (notify >= 0 && !ours) return "Codex already runs another notify program. LidGuard left it unchanged; remove it first to connect.";
                // TOML literal strings keep backslashes as they are
                string line = "notify = ['" + Exe + "', '" + Marker + "', 'codex', '" + AgentSignals.Finished + "']";
                if (ours) lines[notify] = line; else lines.Insert(0, line);
            }
            else if (ours) lines.RemoveAt(notify);
            else return null;

            Directory.CreateDirectory(Path.GetDirectoryName(path));
            if (File.Exists(path) && !File.Exists(path + ".lidguard-backup")) File.Copy(path, path + ".lidguard-backup");
            File.WriteAllLines(path, lines, new UTF8Encoding(false));
            return null;
        }
        catch (Exception ex) { return "Could not update the Codex config: " + ex.Message; }
    }
}

// JavaScriptSerializer writes everything on one line; settings files people read should stay readable
static class Json
{
    public static string Pretty(object value)
    {
        var sb = new StringBuilder();
        Write(sb, value, 0);
        return sb.ToString();
    }

    static void Write(StringBuilder sb, object v, int depth)
    {
        string pad = new string(' ', (depth + 1) * 2), close = new string(' ', depth * 2);
        var dict = v as IDictionary<string, object>;
        if (dict != null)
        {
            if (dict.Count == 0) { sb.Append("{}"); return; }
            sb.Append("{\n");
            int i = 0;
            foreach (var pair in dict)
            {
                sb.Append(pad).Append(Quote(pair.Key)).Append(": ");
                Write(sb, pair.Value, depth + 1);
                sb.Append(++i < dict.Count ? ",\n" : "\n");
            }
            sb.Append(close).Append('}');
            return;
        }
        if (v is IEnumerable && !(v is string))
        {
            var items = new List<object>();
            foreach (var item in (IEnumerable)v) items.Add(item);
            if (items.Count == 0) { sb.Append("[]"); return; }
            sb.Append("[\n");
            for (int i = 0; i < items.Count; i++)
            {
                sb.Append(pad);
                Write(sb, items[i], depth + 1);
                sb.Append(i + 1 < items.Count ? ",\n" : "\n");
            }
            sb.Append(close).Append(']');
            return;
        }
        sb.Append(new JavaScriptSerializer().Serialize(v));   // strings, numbers, true/false, null
    }

    static string Quote(string s) { return new JavaScriptSerializer().Serialize(s); }
}
