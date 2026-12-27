using System;
using System.Collections.Generic;
using System.Net;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

// Phone alerts through ntfy (https://ntfy.sh, or a server of your own). Install the ntfy app on the
// phone and subscribe to the same topic. Nothing is sent until a topic is set. Alerts say which agent
// or event it was and when, never a folder, file or prompt.
static class PhoneAlerts
{
    public const string DefaultServer = "https://ntfy.sh";
    public static string Topic { get { return Config.Get("ntfy.topic"); } }
    public static string Server { get { string s = Config.Get("ntfy.server", DefaultServer).Trim().TrimEnd('/'); return s.Length == 0 ? DefaultServer : s; } }
    public static bool Enabled { get { return Topic.Length > 0; } }

    // what to send; each can be turned off on its own
    public static bool OnFinish { get { return Config.On("alert.finish", true); } }
    public static bool OnInput { get { return Config.On("alert.input", true); } }
    public static bool OnSecurity { get { return Config.On("alert.security", true); } }
    public static bool OnPower { get { return Config.On("alert.power", true); } }

    // ntfy topics are open to anyone who knows the name, so the suggestion is long and random
    public static string NewTopic()
    {
        const string chars = "abcdefghijkmnopqrstuvwxyz23456789";
        var bytes = new byte[16];
        using (var rng = System.Security.Cryptography.RandomNumberGenerator.Create()) rng.GetBytes(bytes);
        var sb = new StringBuilder("lidguard-");
        foreach (var b in bytes) sb.Append(chars[b % chars.Length]);
        return sb.ToString();
    }

    // sends in the background; failures are ignored (a missed alert must never disturb a session)
    public static void Send(string title, string message, string tag, bool urgent = false)
    {
        if (!Enabled) return;
        string server = Server, topic = Topic;
        ThreadPool.QueueUserWorkItem(_ => { try { Post(server, topic, title, message, tag, urgent); } catch { } });
    }

    // for the Test button: returns null when the alert was accepted, or what went wrong
    public static string Test(string server, string topic)
    {
        if (topic.Trim().Length == 0) return "Enter a topic first.";
        server = server.Trim().TrimEnd('/');
        if (server.Length == 0) server = DefaultServer;
        try { Post(server, topic.Trim(), "LidGuard test", "Alerts from this PC will arrive here.", "white_check_mark", false); return null; }
        catch (WebException ex) { return "Could not reach " + server + ": " + ex.Message; }
        catch (Exception ex) { return ex.Message; }
    }

    static void Post(string server, string topic, string title, string message, string tag, bool urgent)
    {
        Net.UseModernTls();
        var body = new Dictionary<string, object>
        {
            { "topic", topic }, { "title", title }, { "message", message },
            { "tags", new[] { tag } }, { "priority", urgent ? 4 : 3 }
        };
        using (var client = new WebClient())
        {
            client.Encoding = Encoding.UTF8;
            client.Headers[HttpRequestHeader.ContentType] = "application/json";
            client.Headers[HttpRequestHeader.UserAgent] = "LidGuard";
            client.UploadString(server, new JavaScriptSerializer().Serialize(body));
        }
    }
}

static class Net
{
    // .NET 4 defaults to old TLS versions that most servers now refuse
    public static void UseModernTls() { ServicePointManager.SecurityProtocol |= (SecurityProtocolType)3072; }   // TLS 1.2
}

// Opt-in check for a newer LidGuard on GitHub, at most once a day. It reads the public release list
// and sends nothing but the request itself.
static class Updates
{
    public const string Repo = "ahyaanlakhani/lid-guard";
    public static readonly Version Current = Assembly.GetExecutingAssembly().GetName().Version;
    public static bool Enabled { get { return Config.On("updates.check"); } }

    public sealed class Release { public Version Version; public string Url; }

    // null when nothing newer is out (or GitHub could not be reached and quiet is true)
    public static Release Newer()
    {
        Net.UseModernTls();
        using (var client = new WebClient())
        {
            client.Headers[HttpRequestHeader.UserAgent] = "LidGuard";
            client.Headers[HttpRequestHeader.Accept] = "application/vnd.github+json";
            var json = (Dictionary<string, object>)new JavaScriptSerializer().DeserializeObject(client.DownloadString("https://api.github.com/repos/" + Repo + "/releases/latest"));
            var latest = Parse(json["tag_name"] as string);
            Config.Set("updates.last", DateTime.UtcNow.ToString("o"));
            if (latest == null || latest <= Current) return null;
            return new Release { Version = latest, Url = json["html_url"] as string };
        }
    }

    public static bool Due
    {
        get
        {
            DateTime last;
            return Enabled && (!DateTime.TryParse(Config.Get("updates.last"), null, System.Globalization.DateTimeStyles.RoundtripKind, out last) || DateTime.UtcNow - last > TimeSpan.FromHours(24));
        }
    }

    // "v1.2.0" or "1.2" -> 1.2.0.0
    public static Version Parse(string tag)
    {
        if (string.IsNullOrEmpty(tag)) return null;
        string t = tag.TrimStart('v', 'V');
        Version v;
        if (!Version.TryParse(t, out v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
    }
}
