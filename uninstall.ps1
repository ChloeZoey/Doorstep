<#
.SYNOPSIS
Removes Doorstep. Your settings and pins in %LOCALAPPDATA%\Doorstep are kept unless
you pass -RemoveData.

.DESCRIPTION
If the helper for administrator windows was installed (install.ps1 -Elevated), removing its
scheduled task and Program Files folder asks for administrator rights.
#>
[CmdletBinding()]
param(
    [string] $InstallDir = (Join-Path $env:LOCALAPPDATA 'Programs\Doorstep'),
    [switch] $RemoveData,
    # Internal: started from Settings > Apps, in a window that closes when this ends.
    [switch] $FromSettings,
    # Internal: the elevated half.
    [switch] $RemoveHostOnly
)
$ErrorActionPreference = 'Stop'
trap {
    if (-not $FromSettings) { break } # The usual error message.
    Write-Host $_ -ForegroundColor Red
    Read-Host 'Doorstep was not removed. Press Enter to close'
    exit 1
}

$HostDir = Join-Path $env:ProgramFiles 'Doorstep'
$TaskFullName = '\Doorstep\HookHost'
$ShortcutPath = Join-Path ([Environment]::GetFolderPath('Programs')) 'Doorstep.lnk'
$RunKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run'
$UninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Doorstep'
$InstallDir = $ExecutionContext.SessionState.Path.GetUnresolvedProviderPathFromPSPath($InstallDir).TrimEnd('\')

if ($RemoveHostOnly) {
    cmd.exe /c "schtasks /delete /tn `"$TaskFullName`" /f >nul 2>&1"
    if (Test-Path $HostDir) { Remove-Item $HostDir -Recurse -Force }
    return
}

# The whole folder is deleted, so make sure it's Doorstep's.
if ((Test-Path $InstallDir) -and -not (Test-Path (Join-Path $InstallDir 'Doorstep.exe'))) {
    throw "$InstallDir does not have Doorstep in it. Nothing was removed."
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
    $running | Stop-Process
    Start-Sleep -Seconds 3 # Lets the elevated helper exit and release its files.
}

# Only remove the autostart entry and the shortcut if they point at this install.
$run = (Get-ItemProperty $RunKey -Name 'Doorstep' -ErrorAction SilentlyContinue).Doorstep
if ($run -and $run.Trim('"').StartsWith($InstallDir, [StringComparison]::OrdinalIgnoreCase)) {
    Remove-ItemProperty $RunKey -Name 'Doorstep'
}
if (Test-Path $ShortcutPath) {
    $target = (New-Object -ComObject WScript.Shell).CreateShortcut($ShortcutPath).TargetPath
    if ($target.StartsWith("$InstallDir\", [StringComparison]::OrdinalIgnoreCase)) { Remove-Item $ShortcutPath }
}

# Through cmd: Windows PowerShell turns a native command's stderr into an error under 'Stop'.
cmd.exe /c "schtasks /query /tn `"$TaskFullName`" >nul 2>&1"
if ($LASTEXITCODE -eq 0 -or (Test-Path $HostDir)) {
    Write-Host 'Asking for administrator rights to remove the helper for administrator windows...'
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"", '-RemoveHostOnly')
    # Saying no to the prompt is an error here; still remove the rest.
    try { Start-Process powershell.exe -Verb RunAs -ArgumentList $arguments -Wait }
    catch { Write-Warning "The helper was left in place. Run this again and allow it, or delete $HostDir yourself." }
}

if (Test-Path $InstallDir) { Remove-Item $InstallDir -Recurse -Force }
# Last, so that it's still listed if something above went wrong. Only if it's for this install.
$listed = (Get-ItemProperty $UninstallKey -Name 'InstallLocation' -ErrorAction SilentlyContinue).InstallLocation
if ($listed -and $listed -eq $InstallDir) { Remove-Item $UninstallKey -Recurse }
if ($RemoveData) {
    $data = Join-Path $env:LOCALAPPDATA 'Doorstep'
    if (Test-Path $data) { Remove-Item $data -Recurse -Force }
}
Write-Host 'Doorstep is uninstalled.'
