<#
.SYNOPSIS
Installs Doorstep for the current user.

.DESCRIPTION
Copies the program (from a release zip, or built with build.ps1 -Publish) to %LOCALAPPDATA%\Programs\Doorstep, adds a
Start menu shortcut, starts it with Windows and launches it. No administrator rights needed.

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
    # In a release zip the program is in app\ beside this script; in the repository, dist\x64.
    [string] $Source = $(if (Test-Path (Join-Path $PSScriptRoot 'app')) { Join-Path $PSScriptRoot 'app' }
        else { Join-Path $PSScriptRoot 'dist\x64' }),
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Doorstep'),
    [switch] $Elevated,
    [switch] $NoAutostart,
    [switch] $NoShortcut,
    [switch] $NoLaunch,
    # Internal: the elevated half of -Elevated. The account the task runs for.
    [string] $RegisterHostFor
)
$ErrorActionPreference = 'Stop'

$HostDir = Join-Path $env:ProgramFiles 'Doorstep'
$TaskPath = '\Doorstep\'
$TaskName = 'HookHost'
$ShortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'Doorstep.lnk'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'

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
$running = Get-Process Doorstep -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase) }
if ($running) {
    Write-Host 'Closing the installed copy of Doorstep...'
    $running | Stop-Process
    Start-Sleep -Seconds 3 # The elevated helper notices within 2 s and exits.
}

New-Item -ItemType Directory -Force $InstallDir | Out-Null
robocopy $Source $InstallDir /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
if ($LASTEXITCODE -ge 8) { throw "Copying files failed (robocopy exit code $LASTEXITCODE)." }
$exe = Join-Path $InstallDir 'Doorstep.exe'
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

if (-not $NoAutostart) {
    # Same value format the app's own "Start with Windows" switch writes.
    Set-ItemProperty $RunKey -Name 'Doorstep' -Value "`"$exe`""
    Write-Host 'Starts with Windows.'
}

if ($Elevated) {
    $account = "$env:USERDOMAIN\$env:USERNAME"
    if (Test-Administrator) {
        & $PSCommandPath -Source $Source -RegisterHostFor $account
    } else {
        Write-Host 'Asking for administrator rights to set up the helper for administrator windows...'
        $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"",
            '-Source', "`"$Source`"", '-RegisterHostFor', "`"$account`"")
        $process = Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments -Wait -PassThru
        if ($process.ExitCode -ne 0) { Write-Warning 'The helper was not set up; everything else is installed.' }
    }
}

if (-not $NoLaunch) {
    Start-Process $exe
    Write-Host 'Doorstep is running. Press the Windows key.'
}
