# LidGuard

<p align="center">
  <img src="docs/hero.png" alt="LidGuard: lock the screen, keep the PC running with the lid closed, and for as long as your AI agents are working">
</p>

A Windows tray utility for timed, secure closed-lid work sessions, Windows locking, and a customizable privacy cover.

## How to use

<p align="center">
  <img src="docs/steps.png" alt="Four steps: open LidGuard, pick a mode, start a session, close the lid">
</p>

1. **Open LidGuard** from the tray. Set your password and a secret key once.
2. **Pick a mode** under Settings. Privacy locks Windows for work sessions. Casual keeps the PC awake and never locks.
3. **Start a session** with *Secure closed-lid session...* (Privacy) or *Keep awake while agents work...* (Casual). Choose the time, the battery rule, and whether it ends when agents go quiet.
4. **Close the lid.** Work carries on. When the time is up or agents go quiet, your power settings come back.

Ctrl+L locks at any time. Your settings are restored on unlock, after a crash, or on exit.

## Choose the right action

| Action | What it does | Power behavior |
| --- | --- | --- |
| **Privacy cover** (button, tray, or configured shortcut) | Shows a password-protected decorative cover with wallpapers and weather. This is an ordinary desktop application, not a Windows authentication boundary. | Temporarily sets the current plan's AC/DC lid action to do nothing and AC sleep timeout to zero; requests that the system stay awake. |
| **Secure closed-lid session** (button or tray) | Locks Windows and keeps work running for a chosen time. Windows sign-in ends the session. | Temporarily overrides lid and AC sleep settings, with battery safety rules and crash recovery. |
| **Lock Windows** (button or tray) | Requests the Windows lock screen. Sign back in with your Windows credentials. | Leaves Windows power settings unchanged. It does not enable closed-lid work mode. |

Use Windows locking when you need to protect access to your session. The privacy cover's keyboard blocking, foreground handling and crash watchdog are convenience safeguards, not a replacement for Windows security. Do not rely on the cover against someone who can control processes or modify your user files.

When something the cover cannot reach takes the focus, such as Task Manager opened from Ctrl+Alt+Del (it runs as administrator, so its keys cannot be blocked), the cover locks Windows straight away; after you sign back in to Windows it stays up and asks for your LidGuard password as usual. Xbox Game Bar, which draws above every window, is closed if it opens. These hand-offs are only as strong as your Windows password.

## Build and run

Requires 64-bit Windows with the .NET Framework 4.x compiler and desktop components. Video playback uses Windows Media Foundation; availability depends on Windows edition and installed codecs.

```powershell
# Compile only; does not install or launch LidGuard.
.\build.ps1 -NoInstall

# Run the compiled app manually.
.\bin\LidGuard.exe

# Build, install for the current user, create shortcuts, enable startup, and launch.
.\build.ps1
```

Exit any running LidGuard instance before installing an update. The build checks compilation failures. Installation first runs recovery and aborts if recovery is incomplete.

Set a password for the privacy cover. The default shortcut is Ctrl+L, which can conflict with other apps; change it or turn it off in settings. Use the **Lock Windows** button for Windows authentication without setting a separate cover password.

## Secure closed-lid sessions

Choose **Secure closed-lid session...** in the window or tray. Select a duration from 1 minute to 24 hours (default: two hours). **Only while plugged in** is enabled by default: disconnecting the charger ends the override on the next check. Disable it to allow battery operation and choose a cutoff from 10% to 90% (default: 20%). Unknown power-source information, or unknown battery charge while on battery, prevents or ends a session.

The optional **Turn off displays after Windows locks** checkbox requests display power-off once Windows confirms the session is locked. It is off by default. Normal keyboard/mouse activity can wake the display; Windows authentication still applies. Display power behavior depends on Windows and the monitor driver. If the request fails, the secure work session continues.

**Start and lock Windows** applies the temporary power settings and requests the Windows lock screen. It requires Windows authentication; no separate cover password is needed. The window shows remaining minutes, and the window/tray offers **End session**.

Signing back in, reaching the duration, reaching the battery cutoff, unplugging in AC-only mode, changing power plans, or exiting LidGuard ends the override and restores saved power settings. The app checks once per second; busy Windows or a suspended machine can delay a check. Ending a session restores normal Windows power behavior; it does not force sleep or unlock Windows. The existing Windows policies determine when the laptop sleeps afterward.

A helper process retries restoration if LidGuard crashes. If Windows does not confirm locking within 15 seconds, the session cancels and restores settings. Startup/recovery retries any remaining power journal. A failed restore is shown as **Recovery needs attention** and blocks new sessions. Privacy cover and secure work sessions cannot run together.

Session choices apply to that session and are not saved as personal preferences. Battery rules and timing currently apply to secure work sessions; the decorative privacy cover retains its existing behavior.

## Modes

Settings → **Mode** chooses what a work session does:

- **Privacy** (default): a work session locks Windows and can turn off displays, for people who need the desktop protected.
- **Casual**: a work session only keeps the PC awake with the lid closed. Nothing is locked, so anyone who opens the lid can use the desktop. The main button reads **Keep awake while agents work...**.

Both modes use the same timer, battery rules and power recovery.

## Agent activity

<p align="center">
  <img src="docs/v1.1-overview.png" alt="The casual screen with one agent waiting for you and two working, next to the Settings pages for phone alerts, agents, automation and security">
</p>

Work sessions can end when agents go quiet. Tick **End when no agent has been working for** (1–240 minutes, default 10). LidGuard watches eight agents: Claude Code, Codex, Gemini CLI, Cursor Agent, Copilot CLI, OpenCode, Amp and Aider. It recognises:

- Claude Code's CLI, when it runs from its Claude Code install folder. The Claude desktop app's own `claude.exe` is ignored.
- `codex.exe`, `gemini.exe`, `cursor-agent.exe`, `opencode.exe`, `amp.exe`, `aider.exe` and the Copilot CLI's `copilot.exe` (the Microsoft Copilot app from the Store is ignored).
- A `node`, `python` or shell process started with one of their npm or Python packages.

An agent counts as **busy** when its process and everything it started used at least 2% of one CPU core in each of two 3-second samples in a row, so a short spike does not count. An open but idle agent doesn't count, and neither does a process that merely exists. A tool, script or dev server started by an agent counts as agent work while it uses CPU, so a long-running background process keeps the session going. Browsers and language servers started by an agent are left out, along with everything they start. Detection is a heuristic: it reads process CPU, not model activity. An agent started by another agent is measured as itself.

### Connect Claude Code and Codex

CPU use cannot show that an agent is waiting for you. Settings → **Agents** → **Connect** fixes that:

- **Claude Code** gets three hooks in its `settings.json` (`Notification`, `Stop`, `UserPromptSubmit`). They run `LidGuard.exe --agent-signal claude ...`, so LidGuard knows the moment Claude asks for a permission or an answer, finishes a turn, or gets a new prompt.
- **Codex** gets LidGuard as its `notify` program in `config.toml`, so LidGuard hears when a turn completes.

Only LidGuard's own entries are added or removed, a backup of the original file is kept next to it (`.lidguard-backup`), and a Codex config that already has another `notify` program is left alone. An agent waiting for you shows **Needs you** on the casual screen and in the activity feed, and can send a phone alert.

## Phone alerts

Settings → **Phone alerts** sends notifications through [ntfy](https://ntfy.sh): install the ntfy app, press **New topic**, subscribe to that topic on the phone, and **Send a test**. Alerts are sent when:

- an agent finishes, or needs you (connected agents);
- someone types three wrong passwords at the cover, or unlocks it with the USB key;
- the PC runs hot, the battery drains fast, or a session ends on its own (charger out, battery limit, power plan changed).

Agent alerts are only sent while you are away: the cover is up, a session is running, Windows is locked or the lid is closed. An alert names the agent or event and the time, never a folder, file or prompt. A topic works like a password: anyone who knows it can read the alerts. You can use your own ntfy server instead of ntfy.sh. Nothing is sent until a topic is set.

## Automation

Settings → **Automation**:

- **Start on its own** (casual mode only; privacy mode never locks by itself): when the charger is plugged in (runs until it comes out), when a monitor is connected, or when an agent starts working (both end 10 minutes after agents stop).
- **Energy saver on battery**: while a session or the cover runs on battery, Windows' power mode is set to *Best power efficiency*, and put back afterwards. The previous mode is written to `power-mode.txt` first, so a crash cannot leave it changed.
- **Heat protection**: most laptops don't let apps read their temperature, so LidGuard watches for the CPU slowing itself down to cool off (below 40% of its normal speed while busy, for two minutes) and uses a temperature sensor where Windows exposes one (90 °C). Then the session ends, and if nobody is at the PC (lid closed, cover up or Windows locked) it sleeps. The cover stays up through sleep.

Settings → **Agents** → **When the agents finish** chooses what happens when a session ends because no agent is working: nothing, sleep, hibernate or shut down. Sleep, hibernate and shut down wait 60 seconds first, with a window to cancel.

## More ways to unlock

Settings → **Security**:

- **USB key**: turns a USB stick into a key. The stick holds a random token; LidGuard keeps only a salted hash of it together with the stick's volume serial, so a copy on another stick does not work. It only unlocks when plugged in after the cover went up, so a stick left in the PC opens nothing.
- **Windows Hello**: where Hello is set up, press F2 or click your picture on the cover. Windows draws its own prompt over the cover and checks your face, fingerprint or PIN; LidGuard only learns whether it passed. While that prompt is open, keys reach it and the cover does not take the focus back from it.
- **Lock when you walk away**: pick a paired Bluetooth phone or watch, and the cover goes up once it has been disconnected for 30 seconds (privacy mode). Phones can drop the connection while asleep, so a watch or headphones you wear may work better. Windows' own Dynamic Lock does the same for the Windows lock.
- **Unlock attempts**: wrong passwords and secret keys, unlocks by USB key or Hello, and the cover following a virtual desktop switch are listed here and in `attempts.log`, never what was typed. After you unlock, a notice says how many wrong attempts there were.

The password always works as well.

## Command line

LidGuard.exe is a window app, so a console does not wait for it; the installer adds `lidguard.cmd` next to it, which does:

```powershell
& "$env:LOCALAPPDATA\Programs\LidGuard\lidguard.cmd" --status   # exit code 0 not locked, 1 locked, 2 not running
& "$env:LOCALAPPDATA\Programs\LidGuard\lidguard.cmd" --lock     # put up the privacy cover
```

`--awake-while <pid>` keeps the PC awake until that process exits, and `--awake-for <minutes>` for that long (system sleep only; the lid setting is not changed). `--agent-signal <agent> <state>` is what the agent hooks call (`needs-input`, `finished` or `working`). `--help` lists everything.

## Recovery status

The window and tray show **No recovery needed**, explain that an active session will restore its settings on completion, or list the settings needing recovery: power, desktop controls, and notifications. **Retry recovery** is available in both places when saved state remains and no cover or work session is active. It retries restoration without restarting the app. Failed restoration preserves recovery files; legacy power journals still require the manual steps below. A failed launch of notification restoration also retains its flag for another retry.

## Recovery and uninstall

Unlock the privacy cover and select **Exit** in the tray first. Then run:

```powershell
.\uninstall.ps1          # keeps preferences and password hashes
.\uninstall.ps1 -Purge   # also removes saved user data after recovery succeeds
```

Uninstall refuses to kill running instances, including the watchdog. It runs the installed executable with `--recover` and requires a successful exit before removing files. Recovery exit codes: 0 = complete, 1 = recovery state remains, 2 = another instance exists.

After a crash, relaunch LidGuard to retry recovery, or run a newly built executable without opening the UI:

```powershell
$p = Start-Process .\bin\LidGuard.exe -ArgumentList '--recover' -PassThru -Wait
$p.ExitCode
```

Recovery data is in `%APPDATA%\LidGuard` (or `LIDGUARD_HOME`, if set). Do not delete `restore.txt`, `guard.txt`, `dnd.flag` or `power-mode.txt` while recovery is incomplete. Failed power restoration retains its journal for another attempt. A deleted power plan or denied permission may require manual intervention.

New `restore.txt` files contain the original plan GUID followed by AC lid action, battery lid action, and AC sleep timeout in seconds. Restoration targets that original plan and does not switch away from a different plan you selected.

Older three-value journals have no plan GUID. Automatic recovery preserves these without guessing which plan to modify. In Windows Power Options, select the plan used during the old cover session and restore its lid and sleep settings using those saved values (lid: 0 = do nothing, 1 = sleep, 2 = hibernate, 3 = shut down). Only after verifying the settings should you remove that legacy `restore.txt` and retry recovery/uninstall. Keep a copy if unsure.

## Checks

```powershell
.\tests\run.ps1
```

The tests use simulated power and Windows session operations; they never change machine power settings or lock Windows. They cover plan switching, original values, failed writes, corrupt journals, legacy recovery files, timer boundaries, charger changes, battery cutoffs, missing telemetry, Windows sign-in, lock confirmation, lock/monitor startup failures, session cleanup, recovery retries, and display-off requests after lock confirmation. Feature checks cover agent detection, agent signals, the Claude Code and Codex connectors (on copies in temporary folders), stored settings, update version parsing, finish de-duplication and virtual desktop lookup. GitHub Actions builds and runs these tests on Windows.

### Security probe

```powershell
.\tests\security\run.ps1
```

This locks an isolated test copy of LidGuard, with its own data folder and a throwaway password that is also written on the test copy's cover. It then tries the known ways past the cover:
- Windows shortcuts, Game Bar, Alt+Tab, Start, Task Manager, screenshot keys and virtual desktop switches
- accessibility shortcuts and media keys
- an app taking the focus
- ending the watchdog
- a second launch
- guessing the password

Every check that passes is a way in that stays closed. If Windows locks during the run, the probe waits for you to sign back in and then finishes; it always unlocks the test copy and closes any virtual desktop it created before it ends. It needs an interactive desktop and no other LidGuard running. Add `-IncludeWindowsLock` to also check that Task Manager hands over to the Windows lock; you sign back in to let it finish. CI compiles the probe but cannot run it.

### Agents

`.claude/agents/` holds two Claude Code agents for this repository:
- `security-agent` owns the cover's threat model and the security probe.
- `test-agent` owns the build and the test suites.

Both stop only the processes they started, never stop a locked LidGuard, and report what they could not test.

Before a release, manually verify on a test machine: lid close/open on AC and battery, multi-monitor changes, cover unlock, process crash/watchdog recovery, failed restoration, installation/uninstall, Windows lock/sign-in, secure session timeout, charger disconnect, battery threshold, lock failure, and crash recovery during a secure session. Automated checks do not exercise those desktop interactions.

## Data and limitations

Passwords, recovery keys and the USB key token are stored as salted PBKDF2 hashes locally. Weather and city search use Open-Meteo. Phone alerts go to the ntfy server you choose, only once a topic is set. The update check (off by default) reads GitHub's public release list once a day. Connecting an agent edits that agent's own settings file, with a backup. Custom wallpaper videos remain local. The app temporarily changes accessibility shortcut behavior and hides taskbars during the cover; recovery restores saved state.

Hardware, firmware, Windows policy, and power-plan changes can affect closed-lid behavior. Keep ventilation clear while the machine runs. Windows secure locking uses normal Windows power behavior.

## License

No open-source license has been selected. Repository visibility alone does not grant redistribution or reuse permissions; contact the owner for permission.
