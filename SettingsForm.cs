using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Windows.Forms;

// Settings that came with 1.1: phone alerts, agent connections, automation, unlock methods and
// updates. One page at a time, picked on the left.
class SettingsForm : Form
{
    readonly App app;
    readonly Panel content = new Panel { AutoScroll = true };
    readonly List<RButton> navButtons = new List<RButton>();
    readonly int pad = Ui.S(20), navW = Ui.S(170), pageW = Ui.S(470);
    static readonly string[] Pages = { "Phone alerts", "Agents", "Automation", "Security", "About" };

    public SettingsForm(App app, string page = null)
    {
        this.app = app;
        Text = "LidGuard settings";
        Icon = AppIcon.Full;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = Ui.F(10);
        DoubleBuffered = true;
        BackColor = Theme.Current.Bg;

        int y = pad;
        var heading = Ui.Lbl("Settings", Ui.F(15, "Semibold"));
        heading.SetBounds(pad, y, navW, Ui.S(30));
        Controls.Add(heading);
        y += Ui.S(46);
        foreach (var name in Pages)
        {
            var b = new RButton { Text = name, Font = Ui.F(10) };
            b.SetBounds(pad, y, navW, Ui.S(38));
            string picked = name;
            b.Click += (a, e) => Show(picked);
            navButtons.Add(b);
            Controls.Add(b);
            y += Ui.S(44);
        }
        var version = Ui.Lbl("Version " + Updates.Current.ToString(3), Ui.F(9), "muted");
        version.SetBounds(pad, y + Ui.S(8), navW, Ui.S(20));
        Controls.Add(version);

        int h = Math.Min(Ui.S(640), Screen.PrimaryScreen.WorkingArea.Height - Ui.S(80));
        content.SetBounds(pad + navW + pad, pad, pageW + SystemInformation.VerticalScrollBarWidth, h - pad * 2);
        Controls.Add(content);
        ClientSize = new Size(content.Right + pad, h);
        Show(page ?? Pages[0]);
    }

    protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Ui.TitleBar(this); }

    void Show(string page)
    {
        foreach (var b in navButtons) b.Primary = b.Text == page;
        foreach (Control c in content.Controls) c.Dispose();
        content.Controls.Clear();
        content.AutoScrollPosition = Point.Empty;
        int y = 0;
        if (page == "Phone alerts") y = AlertsPage();
        else if (page == "Agents") y = AgentsPage();
        else if (page == "Automation") y = AutomationPage();
        else if (page == "Security") y = SecurityPage();
        else y = AboutPage();
        content.AutoScrollMinSize = new Size(0, y + pad);
        Ui.Retheme(this);
        Invalidate(true);
    }

    // ----- building blocks -----

    Label Title(string text, ref int y)
    {
        var l = Ui.Lbl(text, Ui.F(13, "Semibold"));
        l.SetBounds(0, y, pageW, Ui.S(26));
        content.Controls.Add(l);
        y += Ui.S(30);
        return l;
    }

    Label Note(string text, ref int y, string tag = "muted")
    {
        var f = Ui.F(9.5f);
        int hh = TextRenderer.MeasureText(text, f, new Size(pageW, 0), TextFormatFlags.WordBreak).Height;
        var l = Ui.Lbl(text, f, tag);
        l.SetBounds(0, y, pageW, hh);
        content.Controls.Add(l);
        y += hh + Ui.S(12);
        return l;
    }

    Card NewCard(int rows, ref int y)
    {
        var c = new Card();
        c.SetBounds(0, y, pageW, Ui.S(62) * rows);
        content.Controls.Add(c);
        y = c.Bottom + Ui.S(18);
        return c;
    }

    // one row: title and muted subtitle on the left, a control on the right; returns the subtitle
    static Label Row(Card card, int i, string title, string sub, Control right, int reserve = 0)
    {
        int rh = Ui.S(62), top = i * rh, p = Ui.S(16);
        if (i > 0) card.Dividers.Add(top);
        int textW = card.Width - p * 2;
        if (right != null)
        {
            right.Location = new Point(card.Width - p - right.Width, top + (rh - right.Height) / 2);
            card.Controls.Add(right);
            textW = right.Left - p - Ui.S(12) - reserve;
        }
        var t1 = Ui.Lbl(title, Ui.F(10.5f));
        t1.SetBounds(p, top + Ui.S(11), textW, Ui.S(22));
        var t2 = Ui.Lbl(sub, Ui.F(9f), "muted");
        t2.SetBounds(p, top + Ui.S(33), textW, Ui.S(18));
        t2.AutoEllipsis = true;
        card.Controls.Add(t1);
        card.Controls.Add(t2);
        return t2;
    }

    static Toggle Switch(string key, bool fallback, Action changed = null)
    {
        var t = new Toggle { Checked = Config.On(key, fallback) };
        t.CheckedChanged += (a, e) => { Config.Set(key, t.Checked); if (changed != null) changed(); };
        return t;
    }

    static RButton Button(string text, int width = 110, bool chevron = false)
    {
        return new RButton { Text = text, Chevron = chevron, Size = new Size(Ui.S(width), Ui.S(34)) };
    }

    // runs slow work (network, Bluetooth) off the window thread, then shows the result on it
    void Background<T>(Func<T> work, Action<T> done)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            T result;
            try { result = work(); } catch { result = default(T); }
            try { BeginInvoke((Action)(() => { if (!IsDisposed) done(result); })); } catch (InvalidOperationException) { }
        });
    }

    // ----- pages -----

    int AlertsPage()
    {
        int y = 0;
        Title("Phone alerts", ref y);
        Note("A notification on your phone when an agent finishes or needs you, when someone types a wrong password, or when the PC runs hot. " +
             "Agent alerts only come while you are away: the cover is up, a session is running, Windows is locked or the lid is closed.", ref y);
        Note("Alerts go through ntfy. Install the ntfy app, subscribe to the topic below and keep it private: anyone who knows the topic can read the alerts. " +
             "An alert names the agent or event and the time, never a folder, file or prompt.", ref y);

        var card = NewCard(3, ref y);
        var server = new RBox(false, PhoneAlerts.DefaultServer, 10f) { Size = new Size(Ui.S(230), Ui.S(36)) };
        server.Box.Text = Config.Get("ntfy.server", PhoneAlerts.DefaultServer);
        var topic = new RBox(false, "Not set: alerts are off", 10f) { Size = new Size(Ui.S(230), Ui.S(36)) };
        topic.Box.Text = PhoneAlerts.Topic;
        Row(card, 0, "Server", "ntfy.sh, or your own", server);
        var topicSub = Row(card, 1, "Topic", PhoneAlerts.Enabled ? "Alerts are on" : "Alerts are off", topic);
        var make = Button("New topic", 120);
        var test = Button("Send a test", 120);
        test.Primary = true;
        var testSub = Row(card, 2, "Check it", "Sends one alert", test, make.Width + Ui.S(8));
        make.Location = new Point(test.Left - Ui.S(8) - make.Width, test.Top);
        card.Controls.Add(make);
        server.Box.TextChanged += (a, e) => Config.Set("ntfy.server", server.Value.Trim());
        topic.Box.TextChanged += (a, e) =>
        {
            Config.Set("ntfy.topic", topic.Value.Trim());
            topicSub.Text = PhoneAlerts.Enabled ? "Alerts are on" : "Alerts are off";
            app.ApplySettings();
        };
        make.Click += (a, e) => topic.Box.Text = PhoneAlerts.NewTopic();
        test.Click += (a, e) =>
        {
            testSub.Text = "Sending...";
            string s = server.Value, t = topic.Value;
            Background(() => PhoneAlerts.Test(s, t), error => testSub.Text = error ?? "Sent. Check your phone.");
        };

        Title("Send an alert when", ref y);
        var what = NewCard(4, ref y);
        Row(what, 0, "An agent finishes", "Claude Code, Codex and the others", Switch("alert.finish", true));
        Row(what, 1, "An agent needs you", "A permission prompt or a question (connect the agent first)", Switch("alert.input", true));
        Row(what, 2, "Someone tries to unlock", "Wrong passwords at the cover, and unlocks by USB key", Switch("alert.security", true));
        Row(what, 3, "Power and heat", "Running hot, fast battery drain, a session ending", Switch("alert.power", true));
        return y;
    }

    int AgentsPage()
    {
        int y = 0;
        Title("Agents", ref y);
        Note("LidGuard sees " + string.Join(", ", AgentWatch.Known) + " by the work they do. " +
             "Connecting an agent also tells LidGuard the moment it finishes a turn or waits for you, which CPU use alone cannot show.", ref y);

        var card = NewCard(2, ref y);
        var claude = Button(AgentHooks.ClaudeConnected ? "Disconnect" : "Connect");
        var codex = Button(AgentHooks.CodexConnected ? "Disconnect" : "Connect");
        var claudeSub = Row(card, 0, "Claude Code", AgentHooks.ClaudeConnected ? "Connected: hooks in " + AgentHooks.ClaudeSettings : "Adds three hooks to Claude Code's settings", claude);
        var codexSub = Row(card, 1, "Codex", AgentHooks.CodexConnected ? "Connected: notify in " + AgentHooks.CodexConfig : "Sets LidGuard as Codex's notify program", codex);
        claude.Click += (a, e) =>
        {
            bool connect = !AgentHooks.ClaudeConnected;
            string error = AgentHooks.ConnectClaude(connect);
            claudeSub.Text = error ?? (connect ? "Connected. New Claude Code sessions report to LidGuard." : "Disconnected.");
            claude.Text = AgentHooks.ClaudeConnected ? "Disconnect" : "Connect";
        };
        codex.Click += (a, e) =>
        {
            bool connect = !AgentHooks.CodexConnected;
            string error = AgentHooks.ConnectCodex(connect);
            codexSub.Text = error ?? (connect ? "Connected. New Codex sessions report to LidGuard." : "Disconnected.");
            codex.Text = AgentHooks.CodexConnected ? "Disconnect" : "Connect";
        };
        Note("Each change keeps a backup of the original file (.lidguard-backup) and touches only LidGuard's own entries.", ref y);

        Title("When the agents finish", ref y);
        var finish = NewCard(1, ref y);
        var action = Button(FinishAction.Current, 150, true);
        Row(finish, 0, "Then", "When a session ends because no agent is working", action);
        var menu = MenuRenderer.NewMenu();
        foreach (var name in FinishAction.Names)
        {
            string picked = name;
            menu.Items.Add(new ToolStripMenuItem(name, null, (a, e) => { Config.Set("finish.action", picked); action.Text = picked; }) { Checked = name == FinishAction.Current });
        }
        menu.Opening += (a, e) => { foreach (ToolStripMenuItem i in menu.Items) i.Checked = i.Text == FinishAction.Current; };
        action.Click += (a, e) => menu.Show(action, new Point(0, action.Height + Ui.S(4)));
        Note("Sleep, hibernate and shut down wait 60 seconds first, with a window to cancel.", ref y);
        return y;
    }

    int AutomationPage()
    {
        int y = 0;
        Title("Start on its own", ref y);
        Note("In casual mode LidGuard can start keeping the PC awake by itself. Privacy mode never starts a lock on its own.", ref y);
        var start = NewCard(3, ref y);
        Row(start, 0, "When the charger is plugged in", "Runs until the charger comes out", Switch("trigger.charger", false));
        Row(start, 1, "When a monitor is connected", "Ends 10 minutes after agents stop", Switch("trigger.monitor", false));
        Row(start, 2, "When an agent starts working", "Ends 10 minutes after agents stop", Switch("trigger.agent", false, app.ApplySettings));

        Title("While a session runs", ref y);
        var run = NewCard(2, ref y);
        Row(run, 0, "Energy saver on battery", "Best power efficiency, put back afterwards", Switch("saver.battery", true));
        Row(run, 1, "Heat protection", "Ends the session and sleeps if the PC runs hot", Switch("heat.guard", true));
        Note("Windows does not let apps read the temperature on most laptops, so heat protection watches for the CPU slowing itself down to cool off for two minutes. Where Windows exposes a temperature sensor, 90 °C counts as too hot.", ref y);
        return y;
    }

    int SecurityPage()
    {
        int y = 0;
        Title("More ways to unlock", ref y);
        var unlock = NewCard(2, ref y);

        // USB key
        var usb = Button(UsbKey.Configured ? "Remove" : "Make a key", 120, !UsbKey.Configured);
        var usbSub = Row(unlock, 0, "USB key", UsbKey.Configured ? "Plug it in at the cover to unlock" : "Turns a USB stick into a key", usb);
        var usbMenu = MenuRenderer.NewMenu();
        usb.Click += (a, e) =>
        {
            if (UsbKey.Configured)
            {
                UsbKey.Forget();
                usb.Text = "Make a key"; usb.Chevron = true;
                usbSub.Text = "Removed. The file on the stick no longer unlocks anything.";
                return;
            }
            usbMenu.Items.Clear();
            foreach (var d in UsbKey.Removable())
            {
                var drive = d;
                string label = drive.Name + " " + (string.IsNullOrEmpty(drive.VolumeLabel) ? "USB drive" : drive.VolumeLabel);
                usbMenu.Items.Add(label, null, (s, ev) =>
                {
                    try
                    {
                        UsbKey.Create(drive);
                        usb.Text = "Remove"; usb.Chevron = false;
                        usbSub.Text = "Key written to " + drive.Name + ". Plug it in at the cover to unlock.";
                    }
                    catch (Exception ex) { usbSub.Text = "Could not write the key: " + ex.Message; }
                });
            }
            if (usbMenu.Items.Count == 0) usbMenu.Items.Add(new ToolStripMenuItem("Plug in a USB stick first") { Enabled = false });
            usbMenu.Show(usb, new Point(0, usb.Height + Ui.S(4)));
        };

        // Windows Hello
        var hello = Switch("hello.unlock", false);
        hello.Enabled = false;
        var helloSub = Row(unlock, 1, "Windows Hello", "Checking...", hello);
        Background(() => Hello.Availability(), availability =>
        {
            bool ok = availability == "Available";
            hello.Enabled = ok || hello.Checked;
            helloSub.Text = ok ? "Click your picture at the cover, or press F2" : "Not set up on this PC (" + availability + ")";
        });
        Note("The password always works too. A USB key only unlocks when it is plugged in after the cover went up, and only the stick it was made on.", ref y);

        // Bluetooth walk-away lock
        Title("Lock when you walk away", ref y);
        var bt = NewCard(2, ref y);
        string btName = Config.Get("bt.name");
        var device = Button(btName.Length > 0 ? btName : "Choose", 170, true);
        Row(bt, 0, "Device", "A phone or watch paired with this PC", device);
        Row(bt, 1, "Put up the cover when it disconnects", "After it has been gone for 30 seconds", Switch("bt.lock", false, app.ApplySettings));
        var devMenu = MenuRenderer.NewMenu();
        device.Click += (a, e) =>
        {
            device.Text = "Looking...";
            Background(() => BluetoothWatch.PairedDevices(), list =>
            {
                device.Text = Config.Get("bt.name").Length > 0 ? Config.Get("bt.name") : "Choose";
                devMenu.Items.Clear();
                if (list != null)
                    foreach (var d in list)
                    {
                        var picked = d;
                        devMenu.Items.Add(new ToolStripMenuItem(d.Name + (d.Connected ? "  (connected)" : ""), null, (s, ev) =>
                        {
                            Config.Set("bt.id", picked.Id); Config.Set("bt.name", picked.Name);
                            device.Text = picked.Name;
                        }) { Checked = picked.Id == Config.Get("bt.id") });
                    }
                if (devMenu.Items.Count == 0) devMenu.Items.Add(new ToolStripMenuItem("No paired devices found") { Enabled = false });
                devMenu.Show(device, new Point(0, device.Height + Ui.S(4)));
            });
        };
        Note("Phones can drop the connection while asleep. If the cover goes up too often, pick a watch or headphones you wear, or turn this off.", ref y);

        // attempts
        Title("Unlock attempts", ref y);
        var recent = AttemptLog.Recent(8);
        var log = NewCard(1, ref y);
        log.Height = Ui.S(24) * Math.Max(1, recent.Count) + Ui.S(20);
        for (int i = 0; i < Math.Max(1, recent.Count); i++)
        {
            var l = Ui.Lbl(recent.Count == 0 ? "None recorded." : recent[i], Ui.F(9.5f), recent.Count == 0 ? "muted" : null);
            l.SetBounds(Ui.S(16), Ui.S(10) + i * Ui.S(24), log.Width - Ui.S(32), Ui.S(22));
            log.Controls.Add(l);
        }
        y = log.Bottom + Ui.S(12);
        var clear = Button("Clear", 100);
        clear.Location = new Point(0, y);
        clear.Click += (a, e) => { AttemptLog.Clear(); Show("Security"); };
        content.Controls.Add(clear);
        y = clear.Bottom + Ui.S(12);
        return y;
    }

    int AboutPage()
    {
        int y = 0;
        Title("About LidGuard", ref y);
        Note("LidGuard " + Updates.Current.ToString(3) + " · github.com/" + Updates.Repo, ref y);
        var card = NewCard(2, ref y);
        Row(card, 0, "Check for updates", "Once a day, from GitHub. Off unless you turn it on", Switch("updates.check", false, app.ApplySettings));
        var now = Button("Check now", 120);
        var nowSub = Row(card, 1, "Latest version", "", now);
        now.Click += (a, e) =>
        {
            nowSub.Text = "Checking...";
            Background(() => { try { var r = Updates.Newer(); return r == null ? "You have the latest version." : "LidGuard " + r.Version.ToString(3) + " is out: " + r.Url; } catch (Exception ex) { return "Could not check: " + ex.Message; } },
                text => nowSub.Text = text);
        };

        Title("Command line", ref y);
        var help = new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, Font = new Font("Consolas", 9f), Text = Cli.Help.Replace("\n", "\r\n") };
        help.BackColor = Theme.Current.Surface;
        help.ForeColor = Theme.Current.Fg;
        int hh = TextRenderer.MeasureText(help.Text, help.Font).Height + Ui.S(10);
        var box = new Card();
        box.SetBounds(0, y, pageW, hh + Ui.S(24));
        help.SetBounds(Ui.S(14), Ui.S(12), pageW - Ui.S(28), hh);
        box.Controls.Add(help);
        content.Controls.Add(box);
        y = box.Bottom + Ui.S(12);
        return y;
    }
}
