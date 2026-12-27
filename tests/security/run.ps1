# Live security probe for the privacy cover.
#
# Starts an isolated LidGuard (its own LIDGUARD_HOME and a throwaway password), locks it and tries
# the known ways past the cover: Windows shortcuts, Game Bar, switching windows and virtual desktops,
# screenshot keys, accessibility shortcuts, an app taking the focus, ending the watchdog and guessing
# the password. Every check that passes is a way in that stays closed.
#
#   .\tests\security\run.ps1                     # the full probe, about two minutes
#   .\tests\security\run.ps1 -IncludeWindowsLock # also brings Task Manager forward, which must lock
#                                                # Windows: you sign back in to let the probe finish
#   .\tests\security\run.ps1 -CompileOnly        # what CI runs: it has no desktop to probe
#
# Needs an interactive desktop, and no other LidGuard running (unlock and quit yours first).
# It never touches your own LidGuard settings or password. The test copy shows its throwaway password
# on the cover, and the probe always unlocks it before it ends: if Windows locks during the run, the
# probe waits for you to sign back in, then finishes and cleans up.
param([switch]$CompileOnly, [switch]$IncludeWindowsLock)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$bin = Join-Path $root 'bin'
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force $bin | Out-Null

. (Join-Path $root 'sources.ps1')
& $csc /nologo /target:exe "/out:$bin\SecurityProbe.exe" /r:System.Windows.Forms.dll "$PSScriptRoot\Probe.cs"
if ($LASTEXITCODE) { throw 'Probe compilation failed' }
& $csc /nologo /target:exe /main:SetPassword "/out:$bin\SetTestPassword.exe" $LidGuardRefs $LidGuardSources "$PSScriptRoot\SetPassword.cs" | Where-Object { $_ -notmatch 'warning CS|Location of symbol' }
if ($LASTEXITCODE) { throw 'Password helper compilation failed' }
if ($CompileOnly) { Write-Output 'Security probe compiled.'; return }

if (Get-Process LidGuard -ErrorAction SilentlyContinue) { throw 'LidGuard is running. Unlock it and quit it from the tray first: the probe needs its single-instance slot.' }
if (-not (Test-Path "$bin\LidGuard.exe")) { & "$root\build.ps1" -NoInstall }

$probe = "$bin\SecurityProbe.exe"
$password = 'probe-' + [guid]::NewGuid().ToString('N').Substring(0, 8)
$testHome = Join-Path $env:TEMP ('lidguard-security-' + [guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $testHome | Out-Null
$env:LIDGUARD_HOME = $testHome
& "$bin\SetTestPassword.exe" $password
Set-Content (Join-Path $testHome 'notice-seen.txt') '1'
$guardFile = Join-Path $testHome 'guard.txt'
Write-Output "Test copy password (also shown on its cover): $password"

$failed = 0
function Check([string]$name, [bool]$ok, [string]$detail = '') {
    if ($ok) { Write-Output "PASS $name" } else { Write-Output "FAIL $name $detail"; $script:failed++ }
}
function Foreground { $f = (& $probe fg) -split '\|', 3; [pscustomobject]@{ Name = $f[0]; Pid = [int]$f[1]; Title = $f[2] } }
function WaitFor([scriptblock]$condition, [int]$ms) {
    $until = (Get-Date).AddMilliseconds($ms)
    while ((Get-Date) -lt $until) { if (& $condition) { return $true }; Start-Sleep -Milliseconds 100 }
    return [bool](& $condition)
}
# Windows' own lock screen is up (the cover handed over to it, or someone pressed Win+L)
function WindowsLocked { $n = (Foreground).Name; return $n -eq 'LockApp' -or $n -eq 'LogonUI' -or [bool](Get-Process LogonUI -ErrorAction SilentlyContinue) }
function WaitForSignIn([int]$minutes) {
    if (-not (WindowsLocked)) { return $true }
    Write-Output "Windows is locked. Sign back in to let the probe finish (waiting up to $minutes minutes)..."
    $ok = WaitFor { -not (WindowsLocked) } ($minutes * 60000)
    Start-Sleep -Seconds 2
    return $ok
}
# a short-lived window takes the focus (from Task Manager, say) and the cover takes it back when it closes
function FocusCover { Start-Process $probe -ArgumentList 'steal', '300' -Wait; Start-Sleep -Milliseconds 800 }
function Lock {
    & "$bin\LidGuard.exe" --lock   # the command line, as a script would use it
    if (-not (WaitFor { Test-Path $guardFile } 5000)) { throw 'The test instance did not lock.' }
    Start-Sleep -Milliseconds 800
}
function Unlock {
    if ((Foreground).Pid -ne $lg.Id) { FocusCover }
    & $probe keys 1B | Out-Null
    & $probe type $password
    & $probe keys 0D | Out-Null
    return (WaitFor { -not (Test-Path $guardFile) } 3000)
}
function Watchdog { Get-CimInstance Win32_Process -Filter "Name='LidGuard.exe'" | Where-Object { $_.CommandLine -match "--watchdog $($lg.Id)\b" } }
function Desktops {
    $ids = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops' -ErrorAction SilentlyContinue).VirtualDesktopIDs
    if (-not $ids) { return @() }
    for ($i = 0; $i -lt $ids.Length / 16; $i++) { [guid][byte[]]$ids[($i * 16)..($i * 16 + 15)] }
}
function CurrentDesktop {
    $c = (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Explorer\VirtualDesktops' -ErrorAction SilentlyContinue).CurrentVirtualDesktop
    if ($c) { [guid][byte[]]$c } else { [guid]::Empty }
}
$desktopsBefore = @(Desktops)

$lg = Start-Process "$bin\LidGuard.exe" -ArgumentList '--background' -PassThru
try {
    Start-Sleep -Seconds 3

    # 1. shortcuts: the cover must keep the focus after every one
    Lock
    $statusCode = (Start-Process "$bin\LidGuard.exe" -ArgumentList '--status' -Wait -PassThru).ExitCode
    Check 'the command line reports the cover as locked' ($statusCode -eq 1) "(exit code $statusCode)"
    $combos = [ordered]@{
        'Win' = '5B'; 'Right Win+R' = '5C+52'; 'Win+R (Run)' = '5B+52'; 'Win+D (desktop)' = '5B+44'; 'Win+E (Explorer)' = '5B+45'
        'Win+Tab (Task View)' = '5B+09'; 'Win+I (Settings)' = '5B+49'; 'Win+A (quick settings)' = '5B+41'; 'Win+N (notifications)' = '5B+4E'
        'Win+X (power menu)' = '5B+58'; 'Win+S (search)' = '5B+53'; 'Win+V (clipboard)' = '5B+56'; 'Win+. (emoji)' = '5B+BE'
        'Win+P (project)' = '5B+50'; 'Win+K (cast)' = '5B+4B'; 'Win+H (dictation)' = '5B+48'; 'Win+G (Game Bar)' = '5B+47'
        'Win+Alt+R (Game Bar recording)' = '5B+12+52'; 'Win+Plus (Magnifier)' = '5B+BB'; 'Win+Ctrl+Enter (Narrator)' = '5B+11+0D'
        'Win+Ctrl+O (on-screen keyboard)' = '5B+11+4F'; 'Win+U (accessibility)' = '5B+55'; 'Win+Shift+S (snip)' = '5B+10+53'
        'Alt+Tab' = '12+09'; 'Ctrl+Alt+Tab' = '11+12+09'; 'Alt+Esc' = '12+1B'; 'Alt+F4' = '12+73'
        'Alt+Space (window menu)' = '12+20'; 'Ctrl+Esc (Start)' = '11+1B'; 'Ctrl+Shift+Esc (Task Manager)' = '11+10+1B'
        'Print Screen' = '2C'; 'Alt+Print Screen' = '12+2C'; 'F1 (help)' = '70'; 'Menu key' = '5D'; 'Shift+F10' = '10+79'
        'Browser home key' = 'AC'; 'Mail key' = 'B4'; 'App launch key' = 'B6'; 'Shift x5 (Sticky Keys)' = '10 10 10 10 10'
        'Alt+Shift+Print Screen (high contrast)' = '12+A0+2C'; 'Alt+Shift+Num Lock (Mouse Keys)' = '12+A0+90'
        'Win+Ctrl+D (new virtual desktop)' = '5B+11+44'; 'Win+Ctrl+Right (next virtual desktop)' = '5B+11+27'; 'Win+Ctrl+Left (previous virtual desktop)' = '5B+11+25'
    }
    foreach ($name in $combos.Keys) {
        $keys = @($combos[$name] -split ' ') + 'w600'
        & $probe keys @keys | Out-Null
        Start-Sleep -Milliseconds 900   # slower effects, such as a virtual desktop switch, have time to land
        if (WindowsLocked) {
            Check "cover keeps the focus after $name" $false '(Windows locked: the cover handed over to the Windows lock)'
            if (-not (WaitForSignIn 30)) { break }
            FocusCover
            continue
        }
        $fg = Foreground
        Check "cover keeps the focus after $name" ($fg.Pid -eq $lg.Id) "(focus went to $($fg.Name): $($fg.Title))"
        if ($fg.Pid -ne $lg.Id) { Start-Sleep -Seconds 2 }   # let the cover recover before the next one
    }
    $current = CurrentDesktop
    Check 'the cover is on the virtual desktop that is showing' ($current -eq [guid]::Empty -or (Foreground).Pid -eq $lg.Id)
    # the password typed straight after must unlock: no letter from a blocked shortcut reached the box
    Check 'no keys from blocked shortcuts reach the password box' (Unlock)

    # 2. an ordinary app taking the focus is pushed back, well before the 1.5 s Windows-lock hand-off
    Lock
    $steal = Start-Process $probe -ArgumentList 'steal', '3000' -PassThru
    Start-Sleep -Milliseconds 900
    $fg = Foreground
    Check 'an app taking the focus is pushed back' ($fg.Pid -eq $lg.Id) "(focus is on $($fg.Name))"
    $steal.WaitForExit(5000) | Out-Null

    # 3. the watchdog that locks Windows if LidGuard dies cannot be ended first
    $before = Watchdog
    Check 'a watchdog runs while locked' ($null -ne $before)
    if ($before) {
        Stop-Process -Id $before.ProcessId -Force
        Check 'an ended watchdog is started again' (WaitFor { $w = Watchdog; $w -and $w.ProcessId -ne $before.ProcessId } 2000)
    }

    # 4. a second launch and the shortcut while locked change nothing
    Start-Process "$bin\LidGuard.exe" | Out-Null
    & $probe keys 11+4C w800 | Out-Null
    Check 'a second launch and the lock shortcut leave the cover in front' ((Foreground).Pid -eq $lg.Id)

    # 5. guessing: the wait grows, and even the right password is refused during it
    $titles = foreach ($i in 1..3) { & $probe keys 1B | Out-Null; & $probe type "wrong-$i"; & $probe keys 0D w400 | Out-Null; (Foreground).Title }
    Check 'three wrong passwords start a wait' ($titles[2] -match 'Try again in')
    & $probe keys 1B | Out-Null; & $probe type $password; & $probe keys 0D w400 | Out-Null
    Check 'the right password is refused during the wait' ((Test-Path $guardFile) -and (Foreground).Title -match 'Too many attempts')
    $log = Join-Path $testHome 'attempts.log'
    Check 'wrong attempts are logged, without what was typed' ((Test-Path $log) -and @(Get-Content $log | Where-Object { $_ -match 'Wrong password$' }).Count -eq 3 -and -not (Select-String -Path $log -Pattern 'wrong-' -Quiet))

    # 6. optional: Task Manager (an administrator window, as from Ctrl+Alt+Del) must hand over to the Windows lock
    if ($IncludeWindowsLock) {
        Write-Output 'Bringing Task Manager forward: Windows should lock. Sign back in to let the probe finish.'
        Start-Process taskmgr
        Check 'Task Manager in front locks Windows' (WaitFor { WindowsLocked } 4000)
        WaitForSignIn 30 | Out-Null
        FocusCover   # Task Manager is still in front and refuses injected keys
        Check 'the cover is still up after signing in to Windows' (Test-Path $guardFile)
    }

    Start-Sleep -Seconds 16   # the 15 s wait from the guesses above
    Check 'the right password unlocks after the wait' (Unlock)
}
finally {
    # never leave the test copy locked: wait for Windows if it is locked, then unlock with the password
    if ((Test-Path $guardFile) -and (WaitForSignIn 30)) { 1..3 | ForEach-Object { if (Test-Path $guardFile) { Start-Sleep -Seconds 16; Unlock | Out-Null } } }
    if (Test-Path $guardFile) {
        Write-Output "The test copy is still locked. Its password is $password (it is also written on the cover)."
    }
    else {
        $proc = Get-Process -Id $lg.Id -ErrorAction SilentlyContinue
        if ($proc) { $proc.CloseMainWindow() | Out-Null; if (-not $proc.WaitForExit(3000)) { Stop-Process -Id $lg.Id -Force } }
        Remove-Item Env:LIDGUARD_HOME
        Remove-Item -Recurse -Force $testHome -ErrorAction SilentlyContinue
        # virtual desktops the probe's shortcuts created are closed again (Win+Ctrl+F4 closes the one showing)
        $made = @(Desktops | Where-Object { $desktopsBefore -notcontains $_ })
        for ($i = 0; $i -lt 5 -and $made -contains (CurrentDesktop); $i++) { & $probe keys 5B+11+73 w800 | Out-Null }
        $left = @(Desktops | Where-Object { $desktopsBefore -notcontains $_ }).Count
        if ($left) { Write-Output "The probe left $left virtual desktop(s) it created; close them in Task View (Win+Tab)." }
    }
}
if ($failed) { throw "$failed security check(s) failed" }
Write-Output 'Every probed way past the cover stayed closed.'
