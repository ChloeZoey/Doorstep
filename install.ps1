<#
.SYNOPSIS
Installs Doorstep for the current user.

.DESCRIPTION
Copies the program (from a release zip, or built with build.ps1 -Publish) to %LOCALAPPDATA%\Programs\Doorstep, adds a
Start menu shortcut, starts it with Windows and launches it. No administrator rights needed.
To remove it: Settings > Apps > Installed apps, or uninstall.ps1.

-Elevated also lets the menu open while an administrator window has focus (Windows doesn't send
keyboard input to a normal app's hooks then). It asks for administrator rights once to copy a
small helper (StartHookHost.exe + StartHook.dll) to Program Files and register a scheduled task
that runs it elevated. The helper goes to Program Files, not your profile, because only
administrators can change files there: a helper in a user-writable folder could be swapped by any
program you run, and would then get administrator rights without a prompt.

.EXAMPLE
.\install.ps1
.\install.ps1 -Elevated
#>
[CmdletBinding()]
param(
    # The program's folder. By default app\ beside this script (in a release zip) or dist\x64 (in the repository).
    [string] $Source,
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Doorstep'),
    [switch] $Elevated,
    [switch] $NoAutostart,
    [switch] $NoShortcut,
    [switch] $NoLaunch,
    # Internal: the elevated half of -Elevated. The account the task runs for.
    [string] $RegisterHostFor
)
$ErrorActionPreference = 'Stop'
# (Not in param: with "powershell -File", $PSScriptRoot is still empty there.)
if (-not $Source) {
    $Source = Join-Path $PSScriptRoot 'app'
    if (-not (Test-Path $Source)) { $Source = Join-Path $PSScriptRoot 'dist\x64' }
}

$HostDir = Join-Path $env:ProgramFiles 'Doorstep'
$TaskPath = '\Doorstep\'
$TaskName = 'HookHost'
$ShortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'Doorstep.lnk'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Doorstep'
$InstallDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallDir).TrimEnd('\')

function Test-Administrator {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

if (-not (Test-Path (Join-Path $Source 'Doorstep.exe'))) {
    throw "No build found in $Source. Run .\build.ps1 -Publish first."
}

# --- Elevated half: helper + scheduled task ---------------------------------------------------
if ($RegisterHostFor) {
    New-Item -ItemType Directory -Force $HostDir | Out-Null
    Copy-Item (Join-Path $Source 'StartHookHost.exe'), (Join-Path $Source 'StartHook.dll') $HostDir -Force

    $action = New-ScheduledTaskAction -Execute (Join-Path $HostDir 'StartHookHost.exe')
    $principal = New-ScheduledTaskPrincipal -UserId $RegisterHostFor -LogonType Interactive -RunLevel Highest
    # No trigger: Doorstep runs the task itself when it starts. No time limit, normal priority.
    $settings = New-ScheduledTaskSettingsSet -ExecutionTimeLimit ([TimeSpan]::Zero) -AllowStartIfOnBatteries `
        -DontStopIfGoingOnBatteries -MultipleInstances IgnoreNew -Priority 4
    Register-ScheduledTask -TaskPath $TaskPath -TaskName $TaskName -Action $action -Principal $principal `
        -Settings $settings -Force `
        -Description 'Lets the Doorstep menu open while an administrator window has focus.' | Out-Null
    Write-Host "Registered $TaskPath$TaskName -> $HostDir\StartHookHost.exe"
    return
}

# --- Per-user install -----------------------------------------------------------------------
$upgrade = Test-Path (Join-Path $InstallDir 'Doorstep.exe')
# Everything else in the folder is deleted, so it must be ours.
if (-not $upgrade -and (Test-Path $InstallDir) -and (Get-ChildItem $InstallDir -Force | Select-Object -First 1)) {
    throw "$InstallDir already has other files in it. Choose an empty or new folder, such as $(Join-Path $InstallDir 'Doorstep')."
}

$session = (Get-Process -Id $PID).SessionId # Not another signed-in user's copy.
function Get-Doorstep { Get-Process Doorstep -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session }
$all = Get-Doorstep
if ($all | Where-Object { -not $_.Path }) {
    Start-Sleep -Seconds 2 # One that is just closing hides its path too.
    $all = Get-Doorstep
}
if ($all | Where-Object { -not $_.Path }) {
    throw 'Doorstep is running as administrator, so it cannot be closed from here. End it in Task Manager (run as administrator) and try again.'
}
$running = $all | Where-Object { $_.Path.StartsWith("$InstallDir\", [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    Write-Host 'Closing the installed copy of Doorstep...'
    $running | Stop-Process
    Start-Sleep -Seconds 3 # The elevated helper notices within 2 s and exits.
}

New-Item -ItemType Directory -Force $InstallDir | Out-Null
# Few retries: the default is a million, 30 seconds apart, for a file that's in use.
robocopy $Source $InstallDir /MIR /R:3 /W:1 /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying files failed (robocopy exit code $LASTEXITCODE)." }
$exe = Join-Path $InstallDir 'Doorstep.exe'
# Kept with the program, for when the download is long gone.
Copy-Item (Join-Path $PSScriptRoot 'uninstall.ps1') $InstallDir -Force
Write-Host "Installed to $InstallDir"

if (-not $NoShortcut) {
    $shell = New-Object -ComObject WScript.Shell
    $link = $shell.CreateShortcut($ShortcutPath)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $InstallDir
    $link.Description = 'Start menu replacement'
    $link.Save()
    Write-Host "Shortcut: $ShortcutPath"
}

# Lists it in Settings > Apps > Installed apps, with an Uninstall button.
New-Item $UninstallKey -Force | Out-Null
$size = [int]((Get-ChildItem $InstallDir -Recurse -File | Measure-Object Length -Sum).Sum / 1KB)
$entry = @{
    DisplayName     = 'Doorstep'
    DisplayVersion  = ((Get-Item $exe).VersionInfo.ProductVersion -split '\+')[0]
    DisplayIcon     = $exe
    Publisher       = 'ChloeZoey'
    URLInfoAbout    = 'https://github.com/ChloeZoey/Doorstep'
    InstallLocation = $InstallDir
    InstallDate     = Get-Date -Format 'yyyyMMdd'
    UninstallString = "powershell.exe -NoProfile -ExecutionPolicy Bypass -File `"$InstallDir\uninstall.ps1`" -InstallDir `"$InstallDir`" -FromSettings"
}
foreach ($name in $entry.Keys) { Set-ItemProperty $UninstallKey -Name $name -Value $entry[$name] }
foreach ($name in 'NoModify', 'NoRepair') { Set-ItemProperty $UninstallKey -Name $name -Value 1 -Type DWord }
Set-ItemProperty $UninstallKey -Name 'EstimatedSize' -Value $size -Type DWord

# An update leaves "Start with Windows" as the user set it.
if (-not $NoAutostart -and -not $upgrade) {
    # Same value format the app's own switch writes.
    Set-ItemProperty $RunKey -Name 'Doorstep' -Value "`"$exe`""
    Write-Host 'Starts with Windows.'
}

# The helper takes over the menu's input, so an old one would keep its old bugs in the new version.
if (-not $Elevated -and (Test-Path (Join-Path $HostDir 'StartHook.dll'))) {
    $Elevated = [bool]('StartHook.dll', 'StartHookHost.exe' | Where-Object {
            (Get-FileHash (Join-Path $HostDir $_)).Hash -ne (Get-FileHash (Join-Path $Source $_)).Hash })
    if ($Elevated) { Write-Host 'The helper for administrator windows needs updating too.' }
}

if ($Elevated) {
    $account = "$env:USERDOMAIN\$env:USERNAME"
    if (Test-Administrator) {
        & $PSCommandPath -Source $Source -RegisterHostFor $account
    } else {
        Write-Host 'Asking for administrator rights to set up the helper for administrator windows...'
        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"",
            '-Source', "`"$Source`"", '-RegisterHostFor', "`"$account`"")
        # Saying no to the prompt is an error here; the rest of the install still counts.
        try { $process = Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments -Wait -PassThru }
        catch { $process = $null }
        if (-not $process -or $process.ExitCode -ne 0) {
            Write-Warning 'The helper was not set up or updated; everything else is installed.'
        }
    }
}

if (-not $NoLaunch) {
    if (Test-Administrator) {
        # Through Explorer, which starts it with normal rights. Started from here it would be an
        # administrator, and so would every program opened from the menu.
        Start-Process explorer.exe "`"$exe`""
    } else {
        Start-Process $exe
    }
    Write-Host 'Doorstep is running. Press the Windows key.'
}
