# The app's source files and references, shared by build.ps1 and the test scripts so they never drift.
$LidGuardSources = 'AgentWatch', 'AgentSignals', 'Alerts', 'Automation', 'Unlocking', 'WorkPolicy', 'SecureWorkSession', 'PowerRecovery',
    'Program', 'Ui', 'SettingsForm', 'CasualForm', 'LockScreen', 'VideoWallpaper' | ForEach-Object { Join-Path $PSScriptRoot "$_.cs" }
# Windows Hello and Bluetooth come from Windows' own runtime metadata, present on every Windows 10/11 PC
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$winmd = Join-Path $env:WINDIR 'System32\WinMetadata'
$LidGuardRefs = @('/r:System.Windows.Forms.dll', '/r:System.Drawing.dll', '/r:System.Web.Extensions.dll',
    "/r:$framework\System.Runtime.dll", "/r:$framework\System.Runtime.InteropServices.WindowsRuntime.dll",
    "/r:$winmd\Windows.Foundation.winmd", "/r:$winmd\Windows.Security.winmd", "/r:$winmd\Windows.Devices.winmd")
